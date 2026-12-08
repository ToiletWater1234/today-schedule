using System;

namespace ReviewWidget
{
    static class ChaoxingSchedule
    {
        public static bool Include(HomeworkItem item, DateTimeOffset now)
        {
            return item.EndsAt.HasValue && item.EndsAt.Value > now && item.EndsAt.Value < now.AddHours(24);
        }
    }
}
