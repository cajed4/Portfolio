// Market Read — piece 1: one volume profile (weekly, day, 1H, 15m or 5m), built from footprint volume at every price.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MarketRead.Core
{
    public class Volume_Profile
    {
        public Profile_Kind Kind;
        public DateTime Start_Et;
        public DateTime End_Et;          // exclusive
        public bool Is_Completed;
        public decimal High, Low, Open, Close;
        public decimal Total_Volume;
        public decimal Delta;
        public bool Has_Bars;

        // poor high / low evidence: how many separate bars reached the extreme (within the tolerance)
        public decimal Extreme_Tolerance;
        public int High_Touch_Count, Low_Touch_Count;

        private readonly int _value_area_percent;
        private readonly decimal _tick_size;
        private readonly SortedDictionary<decimal, decimal> _volume_by_price = new SortedDictionary<decimal, decimal>();
        private bool _value_area_is_stale = true;
        private bool _has_value_area;
        private int _bars_since_value_area;
        public int Value_Area_Refresh_Bars = 1;   // big slow profiles (weekly) only recompute value every N bars
        private decimal _poc, _vah, _val;

        public Volume_Profile(Profile_Kind kind, DateTime start_et, DateTime end_et, int value_area_percent, decimal tick_size)
        {
            Kind = kind;
            Start_Et = start_et;
            End_Et = end_et;
            _value_area_percent = value_area_percent;
            _tick_size = tick_size > 0 ? tick_size : 0.25m;
        }

        public int Price_Row_Count => _volume_by_price.Count;
        public IReadOnlyDictionary<decimal, decimal> Volume_By_Price => _volume_by_price;

        public string Label
        {
            get
            {
                string hour_minute = Start_Et.ToString("HH:mm", CultureInfo.InvariantCulture);
                return Kind == Profile_Kind.Weekly ? "Weekly"
                     : Kind == Profile_Kind.Prior_Week ? "Prior week"
                     : Kind == Profile_Kind.Prior_Day ? "PD"
                     : Kind == Profile_Kind.Session ? "Session"
                     : Kind == Profile_Kind.One_Hour ? "1H " + hour_minute
                     : Kind == Profile_Kind.Fifteen_Minute ? "15m " + hour_minute
                     : "5m " + hour_minute;
            }
        }

        public void Add_Bar(Input_Bar bar)
        {
            if (!Has_Bars) { High = bar.High; Low = bar.Low; Open = bar.Open; Has_Bars = true; High_Touch_Count = Low_Touch_Count = 1; }
            else
            {
                // a new high beyond the tolerance starts the count again; one within it is another touch of the same top
                if (bar.High > High + Extreme_Tolerance) High_Touch_Count = 1;
                else if (bar.High >= High - Extreme_Tolerance) High_Touch_Count++;
                if (bar.Low < Low - Extreme_Tolerance) Low_Touch_Count = 1;
                else if (bar.Low <= Low + Extreme_Tolerance) Low_Touch_Count++;
                High = Math.Max(High, bar.High);
                Low = Math.Min(Low, bar.Low);
            }
            Close = bar.Close;
            Total_Volume += bar.Volume;
            Delta += bar.Delta;
            _bars_since_value_area++;

            if (bar.Price_Levels != null && bar.Price_Levels.Count > 0)
            {
                foreach (var price_level in bar.Price_Levels) Add_Volume_At(price_level.Price, price_level.Volume);
            }
            else Spread_Volume_Over_Range(bar);
            _value_area_is_stale = true;
        }

        /// <summary>Copies another profile's volume in (used to roll a finished session into "prior day").</summary>
        public void Add_Profile(Volume_Profile other)
        {
            if (other == null || !other.Has_Bars) return;
            if (!Has_Bars) { High = other.High; Low = other.Low; Open = other.Open; Has_Bars = true; }
            else { High = Math.Max(High, other.High); Low = Math.Min(Low, other.Low); }
            Close = other.Close;
            Total_Volume += other.Total_Volume;
            Delta += other.Delta;
            foreach (var row in other._volume_by_price) Add_Volume_At(row.Key, row.Value);
            _value_area_is_stale = true;
        }

        private void Add_Volume_At(decimal price, decimal volume)
        {
            _volume_by_price.TryGetValue(price, out var existing_volume);
            _volume_by_price[price] = existing_volume + volume;
        }

        // no footprint (plain OHLCV data): spread the bar's volume evenly over every tick it traded
        private void Spread_Volume_Over_Range(Input_Bar bar)
        {
            decimal lowest_tick = Math.Floor(bar.Low / _tick_size) * _tick_size;
            int tick_rows = Math.Max(1, (int)Math.Round((bar.High - lowest_tick) / _tick_size) + 1);
            decimal volume_per_row = bar.Volume / tick_rows;
            for (int row = 0; row < tick_rows; row++) Add_Volume_At(lowest_tick + row * _tick_size, volume_per_row);
        }

        public decimal Poc { get { Refresh_Value_Area(); return _poc; } }
        public decimal Vah { get { Refresh_Value_Area(); return _vah; } }
        public decimal Val { get { Refresh_Value_Area(); return _val; } }
        public decimal Midpoint => Has_Bars ? (High + Low) / 2m : 0;

        public decimal Average_Row_Volume => _volume_by_price.Count > 0 ? Total_Volume / Math.Max(1, (High - Low) / _tick_size + 1) : 0;

        /// <summary>Volume traded within the given ticks of the high (or low) — a thin tail here means excess, a fat one means a poor extreme.</summary>
        public decimal Volume_Near_Extreme(bool at_high, int ticks)
        {
            decimal edge_price = at_high ? High : Low;
            decimal reach = ticks * _tick_size;
            return _volume_by_price.Where(row => at_high ? row.Key >= edge_price - reach : row.Key <= edge_price + reach).Sum(row => row.Value);
        }

        /// <summary>Standard value-area expansion out from the POC, one row at a time, taking the bigger side first
        /// (same rule as Acceptance vs Denial, so the two read identical levels).</summary>
        private void Refresh_Value_Area()
        {
            if (!_value_area_is_stale) return;
            if (_has_value_area && !Is_Completed && _bars_since_value_area < Value_Area_Refresh_Bars) return;
            _value_area_is_stale = false;
            _has_value_area = true;
            _bars_since_value_area = 0;
            if (_volume_by_price.Count == 0) { _poc = _vah = _val = 0; return; }

            var prices = _volume_by_price.Keys.ToList();
            var volumes = _volume_by_price.Values.ToList();
            decimal total_volume = 0;
            int poc_index = 0;
            for (int k = 0; k < volumes.Count; k++)
            {
                total_volume += volumes[k];
                if (volumes[k] > volumes[poc_index]) poc_index = k;
            }

            decimal target_volume = total_volume * _value_area_percent / 100m;
            decimal included_volume = volumes[poc_index];
            int low_index = poc_index, high_index = poc_index;
            while (included_volume < target_volume && (low_index > 0 || high_index < prices.Count - 1))
            {
                decimal volume_above = high_index < prices.Count - 1 ? volumes[high_index + 1] : -1;
                decimal volume_below = low_index > 0 ? volumes[low_index - 1] : -1;
                if (volume_above >= volume_below) { high_index++; included_volume += volume_above; }
                else { low_index--; included_volume += volume_below; }
            }
            _poc = prices[poc_index];
            _vah = prices[high_index];
            _val = prices[low_index];
        }

        /// <summary>Share of the two value areas that overlap, as a fraction of the narrower one (0..1).</summary>
        public static decimal Value_Area_Overlap(Volume_Profile first, Volume_Profile second)
        {
            if (first == null || second == null || !first.Has_Bars || !second.Has_Bars) return 0;
            decimal overlap_top = Math.Min(first.Vah, second.Vah);
            decimal overlap_bottom = Math.Max(first.Val, second.Val);
            decimal narrower_width = Math.Min(first.Vah - first.Val, second.Vah - second.Val);
            if (overlap_top < overlap_bottom) return 0;
            if (narrower_width <= 0) return 1;
            return Math.Min(1m, (overlap_top - overlap_bottom) / narrower_width);
        }
    }
}
