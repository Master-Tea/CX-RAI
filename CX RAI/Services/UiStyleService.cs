namespace CX_RAI.Services
{
    public static class UiStyleService
    {
        private static readonly object InitializationLock = new object();
        private static bool _initialized;
        private static bool _isMdl2;

        public static void Initialize()
        {
            lock (InitializationLock)
            {
                if (_initialized) return;
                _isMdl2 = UiStylePolicy.UsesMdl2(Models.ServerConfig.GetUiStylePreference(),
                    DeviceCompatibilityService.IsWindows11);
                _initialized = true;
            }
        }

        // Existing windows, cached pages and new views use one style until the process restarts.
        public static bool IsMdl2
        {
            get { Initialize(); return _isMdl2; }
        }

        public static bool IsCurrent => !IsMdl2;

        public static string GetPreference() => Models.ServerConfig.GetUiStylePreference();

        public static void SetPreference(string preference)
        {
            Initialize();
            Models.ServerConfig.SetUiStylePreference(preference);
        }

        public static bool PreferenceRequiresRestart => IsMdl2 !=
            UiStylePolicy.UsesMdl2(GetPreference(), DeviceCompatibilityService.IsWindows11);
    }
}
