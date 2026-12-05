namespace MicaNativeHarness.Stubs
{
    // Lightweight audit of how many production-service entry points the
    // harness actually exercised during the native run.
    internal static class MaterialAccessTelemetry
    {
        public static int InitializeWindowCalls;
        public static int RefreshCalls;
        public static int RefreshElementCalls;
        public static int StyleRoundedControlCalls;
        public static int StyleAssistantReplyBubbleCalls;
        public static int StyleUserMessageBubbleCalls;
        public static int SetPageHeaderBackgroundCalls;
        public static int StyleFlyoutPresenterCalls;
        public static int StyleMenuFlyoutCalls;
        public static int ToggleCalls;
        public static int ThemeSwitches;
        public static int PageSwitches;
        public static int MenuOpens;
        public static int FlyoutOpens;

        public static void Reset()
        {
            InitializeWindowCalls = 0;
            RefreshCalls = 0;
            RefreshElementCalls = 0;
            StyleRoundedControlCalls = 0;
            StyleAssistantReplyBubbleCalls = 0;
            StyleUserMessageBubbleCalls = 0;
            SetPageHeaderBackgroundCalls = 0;
            StyleFlyoutPresenterCalls = 0;
            StyleMenuFlyoutCalls = 0;
            ToggleCalls = 0;
            ThemeSwitches = 0;
            PageSwitches = 0;
            MenuOpens = 0;
            FlyoutOpens = 0;
        }
    }
}