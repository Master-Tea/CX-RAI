using System.IO;

namespace CX_RAI.Shared
{
    internal static class QuickAskEntries
    {
        private static string Marker(string cache, string entry) => Path.Combine(cache, "quick-ask-off-" + entry);

        internal static bool Enabled(string cache, string entry) => !File.Exists(Marker(cache, entry));

        internal static void Set(string cache, string entry, bool enabled)
        {
            var marker = Marker(cache, entry);
            if (enabled) File.Delete(marker);
            else using (File.Create(marker)) { }
        }
    }
}
