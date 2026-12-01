using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.GameTime;

namespace Bums
{
    /// <summary>The in-game clock as an absolute minute count (day * 1440 + minute of the day).</summary>
    public static class GameClock
    {
        public const int MorningHhmm = 700; // knocked-out townspeople wake when the new day starts

        /// <returns>-1 when there's no clock (menus, loading).</returns>
        public static long Now()
        {
            try
            {
                var tm = NetworkSingleton<TimeManager>.Instance;
                if (tm == null) return -1;
                return (long)tm.ElapsedDays * 1440 + Minutes(tm.CurrentTime);
            }
            catch { return -1; }
        }

        /// <summary>
        /// The next 7:00. Before 7:00 that's today's. Whether the game's day counter ticks over at midnight or at
        /// 7:00, the absolute count passes this value exactly when the clock reaches 7:00.
        /// </summary>
        public static long NextMorning()
        {
            try
            {
                var tm = NetworkSingleton<TimeManager>.Instance;
                if (tm == null) return 0;
                long day = tm.ElapsedDays;
                if (tm.CurrentTime >= MorningHhmm) day++;
                return day * 1440 + Minutes(MorningHhmm);
            }
            catch { return 0; }
        }

        static int Minutes(int hhmm) => hhmm / 100 * 60 + hhmm % 100;
    }
}
