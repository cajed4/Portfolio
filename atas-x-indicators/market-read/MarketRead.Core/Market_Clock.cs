// Market Read — piece 1: every time question in one place (Eastern time, Globex day, week, phase, 5-minute slot).

using System;

namespace MarketRead.Core
{
    public class Market_Clock
    {
        private readonly int _fallback_utc_offset_hours;
        private TimeZoneInfo _eastern_zone;
        private bool _eastern_zone_checked;

        public Market_Clock(int fallback_utc_offset_hours) { _fallback_utc_offset_hours = fallback_utc_offset_hours; }

        public bool Using_Fallback_Offset { get; private set; }

        public DateTime To_Eastern(DateTime time_utc)
        {
            if (!_eastern_zone_checked)
            {
                _eastern_zone_checked = true;
                foreach (var zone_id in new[] { "America/New_York", "Eastern Standard Time" })
                {
                    try { _eastern_zone = TimeZoneInfo.FindSystemTimeZoneById(zone_id); break; } catch { }
                }
            }
            if (_eastern_zone != null)
            {
                try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(time_utc, DateTimeKind.Unspecified), _eastern_zone); }
                catch { }
            }
            Using_Fallback_Offset = true;
            return time_utc.AddHours(_fallback_utc_offset_hours);
        }

        /// <summary>The trading date. A Globex day starts at 18:00 ET, so shifting by +6h makes it one calendar date
        /// (Sunday 18:00 belongs to Monday).</summary>
        public static DateTime Globex_Day_Of(DateTime time_et) => time_et.AddHours(6).Date;

        /// <summary>Monday's trading date for the week this time belongs to (the week opens Sunday 18:00 ET).</summary>
        public static DateTime Week_Of(DateTime time_et)
        {
            DateTime globex_day = Globex_Day_Of(time_et);
            int days_since_monday = ((int)globex_day.DayOfWeek + 6) % 7;
            return globex_day.AddDays(-days_since_monday);
        }

        public static Session_Phase Phase_Of(DateTime time_et)
        {
            int minute_of_day = time_et.Hour * 60 + time_et.Minute;
            if (minute_of_day >= 18 * 60 || minute_of_day < 2 * 60) return Session_Phase.Asia;
            if (minute_of_day < 7 * 60 + 30) return Session_Phase.London;
            if (minute_of_day < 9 * 60 + 30) return Session_Phase.Premarket;
            return Session_Phase.New_York;
        }

        public static string Phase_Name(Session_Phase phase) =>
            phase == Session_Phase.Asia ? "Asia" : phase == Session_Phase.London ? "London"
            : phase == Session_Phase.Premarket ? "Premarket" : "New York";

        /// <summary>Minutes since 18:00 ET on the Globex day this time belongs to.</summary>
        public static int Minutes_Into_Globex_Day(DateTime time_et)
        {
            DateTime day_start = Globex_Day_Of(time_et).AddHours(-6);
            return (int)Math.Floor((time_et - day_start).TotalMinutes);
        }

        /// <summary>5-minute slot counted from 18:00 ET (0 = 18:00–18:05, 12 = 19:00–19:05 ...).</summary>
        public static int Five_Minute_Slot_Of(DateTime time_et) => Minutes_Into_Globex_Day(time_et) / 5;

        public static DateTime Floor_To_Minutes(DateTime time, int minutes)
        {
            long ticks_per_bucket = TimeSpan.FromMinutes(minutes).Ticks;
            return new DateTime(time.Ticks / ticks_per_bucket * ticks_per_bucket, time.Kind);
        }

        /// <summary>Start of the 4-hour block this time is in. Blocks line up with the Globex day:
        /// 18:00, 22:00, 02:00, 06:00, 10:00, 14:00 ET (same as TradingView's 4H candles on CME futures).</summary>
        public static DateTime Four_Hour_Block_Of(DateTime time_et)
        {
            DateTime day_start = Globex_Day_Of(time_et).AddHours(-6);
            int block_number = Minutes_Into_Globex_Day(time_et) / 240;
            return day_start.AddHours(4 * block_number);
        }
    }
}
