using System;
using System.Globalization;
using System.Threading;

namespace CX_RAI.Shared
{
    internal static class QuickAskDraftName
    {
        private static long last;
        internal static string Create()
        {
            long previous, timestamp;
            do { previous = Interlocked.Read(ref last); timestamp = Math.Max(previous + 1, DateTime.UtcNow.Ticks); } while (Interlocked.CompareExchange(ref last, timestamp, previous) != previous);
            return timestamp.ToString("D19", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        }

        internal static long Order(string name, DateTimeOffset created)
        {
            if (Guid.TryParseExact(name, "N", out _)) return created.UtcDateTime.Ticks;
            if (name.Length == 52 && name[19] == '-' && Guid.TryParseExact(name.Substring(20), "N", out _) && long.TryParse(name.Substring(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)) return ticks;
            return -1;
        }
    }
}
