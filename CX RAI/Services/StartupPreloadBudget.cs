using System;

namespace CX_RAI.Services
{
    internal static class StartupPreloadBudget
    {
        internal const ulong MinimumHeadroomBytes = 48UL * 1024 * 1024;
        internal const int InteractionQuietMilliseconds = 1500;
        internal const int MaximumStartupWindowSeconds = 120;

        internal static bool HasMemoryHeadroom(ulong usage, ulong limit)
        {
            if (limit == 0 || usage >= limit)
                return false;

            // Reserve both fixed working space and a quarter of the actual UWP allowance.
            ulong reserve = Math.Max(MinimumHeadroomBytes, limit / 4);
            return limit - usage >= reserve;
        }

        internal static bool IsInteractionQuiet(long lastInteraction, long now, long frequency)
        {
            if (frequency <= 0 || now < lastInteraction)
                return false;
            return lastInteraction == 0 ||
                (now - lastInteraction) / (double)frequency >= InteractionQuietMilliseconds / 1000.0;
        }
    }
}
