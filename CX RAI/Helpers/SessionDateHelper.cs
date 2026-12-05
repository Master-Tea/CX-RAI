using System;
using System.Globalization;

namespace CX_RAI.Helpers
{
    // Match the deployed RAI Web sidebar: today, month/day, or year/month/day.
    public static class SessionDateHelper
    {
        public static DateTime GetLocalDate(string updatedAt, string createdAt)
        {
            DateTimeOffset value;
            if (DateTimeOffset.TryParse(updatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out value) ||
                DateTimeOffset.TryParse(createdAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out value))
                return value.LocalDateTime;
            return DateTime.MinValue;
        }

        public static string GetGroupLabel(DateTime date, DateTime now)
        {
            return GetGroupLabel(date, now, false);
        }

        public static string GetGroupLabel(DateTime date, DateTime now, bool isEnglish)
        {
            if (date == DateTime.MinValue) return isEnglish ? "Earlier" : "更早";
            if (date.Date == now.Date) return isEnglish ? "Today" : "今天";
            if (isEnglish)
                return date.ToString(date.Year == now.Year ? "MMM d" : "MMM d, yyyy", new CultureInfo("en-US"));
            return date.Year == now.Year ? date.ToString("M月d日", CultureInfo.InvariantCulture) :
                date.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
        }

        public static string GetTimeLabel(DateTime date, DateTime now)
        {
            return date.Date == now.Date ? date.ToString("HH:mm", CultureInfo.InvariantCulture) : string.Empty;
        }
    }
}
