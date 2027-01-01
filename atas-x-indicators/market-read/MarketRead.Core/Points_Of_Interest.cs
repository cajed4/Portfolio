// Market Read — piece 2: points of interest, found and remembered automatically so they don't have to be
// spotted by hand mid-session. Each one stays noted (across sessions and days) until price deals with it.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MarketRead.Core
{
    public enum Poi_Kind { Poor_High, Poor_Low, Single_Prints, Naked_Poc, High_Delta_Zone, Stacked_Imbalance, Big_Trade_Cluster }

    public class Point_Of_Interest
    {
        public int Id;
        public Poi_Kind Kind;
        public decimal Low, High;
        public int Direction;                 // +1 buyers / -1 sellers for order-flow zones, 0 otherwise
        public string Source = "";            // "Tue", "Asia 21:00", "NY 10:35" ...
        public DateTime Created_Et;
        public int Created_Chart_Bar = -1;
        public bool Is_Active = true;
        public bool Is_Developing;            // single prints of the session still in progress (rebuilt every 5m)
        public DateTime Cleared_Et;
        public string Clear_Reason = "";
        public string Note = "";

        // tracking since creation
        public decimal Traded_Low_Since = decimal.MaxValue, Traded_High_Since = decimal.MinValue;
        public int Side_At_Creation;          // +1 price was above the zone when it formed, -1 below
        public int Closes_Beyond_Far_Side;
        public int Five_Minute_Closes_Since;
        public bool Follow_Through_Judged;
        public decimal Zone_Atr;

        public decimal Middle => (Low + High) / 2m;

        public string Kind_Text =>
            Kind == Poi_Kind.Poor_High ? "poor high"
            : Kind == Poi_Kind.Poor_Low ? "poor low"
            : Kind == Poi_Kind.Single_Prints ? "single prints"
            : Kind == Poi_Kind.Naked_Poc ? "naked POC"
            : Kind == Poi_Kind.High_Delta_Zone ? (Direction > 0 ? "high delta buy" : "high delta sell")
            : Kind == Poi_Kind.Stacked_Imbalance ? (Direction > 0 ? "stacked buy imb." : "stacked sell imb.")
            : (Direction > 0 ? "big buys" : Direction < 0 ? "big sells" : "big trades");

        public string Label => Kind_Text + " · " + Source + (Note != "" ? " · " + Note : "");

        public string Price_Text => Low == High ? Market_Data_Foundation.Price_Text(Low)
            : Market_Data_Foundation.Price_Text(Low) + "–" + Market_Data_Foundation.Price_Text(High);

        public decimal Distance_From(decimal price) => price > High ? price - High : price < Low ? Low - price : 0;
    }

    public class Poi_Event
    {
        public string Event;    // created, cleared, retired, judged
        public Point_Of_Interest Point;
        public DateTime Time_Et;
    }

    public class Points_Of_Interest_Tracker
    {
        private readonly Market_Read_Settings _settings;
        private readonly List<Point_Of_Interest> _active_points = new List<Point_Of_Interest>();
        private readonly List<Point_Of_Interest> _developing_single_prints = new List<Point_Of_Interest>();
        private readonly List<Poi_Event> _pending_events = new List<Poi_Event>();
        private int _next_id = 1;

        // single prints: how many separate 5-minute bars traded each price of the current session
        private readonly Dictionary<decimal, (int periods, DateTime last_period)> _session_row_periods = new Dictionary<decimal, (int, DateTime)>();
        private DateTime _single_print_session_day = DateTime.MinValue;

        // high-delta baseline: |delta| of 5m bars per phase
        private readonly Phase_Percentile_Baseline _absolute_delta_baseline;
        private readonly Dictionary<Session_Phase, List<decimal>> _recent_absolute_delta = new Dictionary<Session_Phase, List<decimal>>();

        public Points_Of_Interest_Tracker(Market_Read_Settings settings)
        {
            _settings = settings;
            _absolute_delta_baseline = new Phase_Percentile_Baseline(settings.Baseline_Sessions);
        }

        private decimal Tick_Size => _settings.Tick_Size > 0 ? _settings.Tick_Size : 0.25m;
        private decimal Round_To_Tick(decimal price) => Math.Round(price / Tick_Size) * Tick_Size;

        public IReadOnlyList<Point_Of_Interest> Active_Points => _active_points;
        public IReadOnlyList<Point_Of_Interest> Developing_Single_Prints => _developing_single_prints;
        public IEnumerable<Point_Of_Interest> All_Visible_Points => _active_points.Concat(_developing_single_prints);

        /// <summary>Created / cleared / judged events since the last call (for the log).</summary>
        public List<Poi_Event> Take_Events()
        {
            var events = _pending_events.ToList();
            _pending_events.Clear();
            return events;
        }

        // =====================================================================
        #region Feeding

        public void On_Closed_Bar(Input_Bar bar, Closed_Bar_Result result, Market_Data_Foundation foundation)
        {
            DateTime bar_time_et = result.Bar_Time_Et;

            // 1) finished profiles leave their unfinished business behind
            if (result.Completed_Session_Profile != null) On_Session_Completed(result.Completed_Session_Profile, bar_time_et, bar.Chart_Bar_Index);
            if (result.Completed_Hour_Profile != null) On_Hour_Completed(result.Completed_Hour_Profile, bar_time_et, bar.Chart_Bar_Index);

            // 2) this bar can finish off existing points (price traded through / touched them)
            Clear_Touched_Points(bar, bar_time_et);

            // 3) track rows for single prints (after the session roll so a new day starts clean)
            Track_Single_Print_Rows(bar, bar_time_et);

            // 4) order-flow zones from this footprint bar
            if (_settings.Track_Stacked_Imbalance_Zones)
                foreach (var stack in result.Stacked_Imbalances) Add_Stacked_Imbalance_Zone(stack, bar, bar_time_et, foundation);
            if (_settings.Track_Big_Trade_Clusters && bar.Big_Trades != null && bar.Big_Trades.Count > 0)
                Look_For_Big_Trade_Cluster(bar, bar_time_et, foundation);

            // 5) per-5m work
            if (result.Closed_Five_Minute_Bar != null) On_Five_Minute_Close(result.Closed_Five_Minute_Bar, bar, foundation);

            Retire_Old_Points(bar_time_et);
        }

        private Point_Of_Interest Add_Point(Poi_Kind kind, decimal low, decimal high, int direction, string source, DateTime created_et,
                                           int chart_bar, string note = "", decimal current_price = 0)
        {
            var point = new Point_Of_Interest
            {
                Id = _next_id++, Kind = kind, Low = Round_To_Tick(Math.Min(low, high)), High = Round_To_Tick(Math.Max(low, high)),
                Direction = direction, Source = source, Created_Et = created_et, Created_Chart_Bar = chart_bar, Note = note,
            };
            if (current_price > 0) point.Side_At_Creation = current_price > point.Middle ? 1 : -1;
            _active_points.Add(point);
            _pending_events.Add(new Poi_Event { Event = "created", Point = point, Time_Et = created_et });
            return point;
        }

        private void Clear_Point(Point_Of_Interest point, DateTime time_et, string reason)
        {
            if (!point.Is_Active) return;
            point.Is_Active = false;
            point.Cleared_Et = time_et;
            point.Clear_Reason = reason;
            _active_points.Remove(point);
            _pending_events.Add(new Poi_Event { Event = "cleared", Point = point, Time_Et = time_et });
        }

        private void Retire_Old_Points(DateTime now_et)
        {
            foreach (var point in _active_points.Where(p => (now_et - p.Created_Et).TotalDays > _settings.Poi_Keep_Days).ToList())
            {
                point.Is_Active = false;
                point.Cleared_Et = now_et;
                point.Clear_Reason = "retired (too old)";
                _active_points.Remove(point);
                _pending_events.Add(new Poi_Event { Event = "retired", Point = point, Time_Et = now_et });
            }
        }

        #endregion

        // =====================================================================
        #region Unfinished business: poor highs / lows, naked POCs, single prints

        private static string Day_Name(DateTime time_et) => Market_Clock.Globex_Day_Of(time_et).ToString("ddd", CultureInfo.InvariantCulture);
        private static string Short_Phase(Session_Phase phase) => phase == Session_Phase.New_York ? "NY" : Market_Clock.Phase_Name(phase);

        /// <summary>A poor extreme has no excess: price reached the same top/bottom on separate bars, or volume
        /// stayed heavy right at the extreme instead of thinning out into a tail.</summary>
        public bool Is_Poor_Extreme(Volume_Profile profile, bool at_high)
        {
            int touches = at_high ? profile.High_Touch_Count : profile.Low_Touch_Count;
            if (touches >= _settings.Poor_Extreme_Touches_Needed) return true;
            decimal average_row_volume = profile.Average_Row_Volume;
            if (average_row_volume <= 0) return false;
            decimal volume_at_extreme_rows = profile.Volume_Near_Extreme(at_high, 1);   // the extreme row and the one next to it
            return volume_at_extreme_rows >= _settings.Poor_Extreme_Row_Volume_Multiple * average_row_volume * 2;
        }

        private void On_Session_Completed(Volume_Profile session, DateTime now_et, int chart_bar)
        {
            string day_name = session.Start_Et.AddHours(6).ToString("ddd", CultureInfo.InvariantCulture);
            if (_settings.Track_Poor_Extremes)
            {
                if (Is_Poor_Extreme(session, at_high: true)) Add_Point(Poi_Kind.Poor_High, session.High, session.High, 0, day_name, now_et, chart_bar, "session");
                if (Is_Poor_Extreme(session, at_high: false)) Add_Point(Poi_Kind.Poor_Low, session.Low, session.Low, 0, day_name, now_et, chart_bar, "session");
            }
            if (_settings.Track_Naked_Pocs && session.Poc > 0) Add_Point(Poi_Kind.Naked_Poc, session.Poc, session.Poc, 0, day_name, now_et, chart_bar, "session");
            if (_settings.Track_Single_Prints)
            {
                foreach (var (low, high) in Single_Print_Runs(only_settled: false))
                    Add_Point(Poi_Kind.Single_Prints, low, high, 0, day_name, now_et, chart_bar);
            }
            _developing_single_prints.Clear();
        }

        private void On_Hour_Completed(Volume_Profile hour, DateTime now_et, int chart_bar)
        {
            string source = Short_Phase(Market_Clock.Phase_Of(hour.Start_Et)) + " " + hour.Start_Et.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (_settings.Track_Poor_Extremes && _settings.Poor_Extremes_From_1H)
            {
                if (Is_Poor_Extreme(hour, at_high: true)) Add_Point(Poi_Kind.Poor_High, hour.High, hour.High, 0, source, now_et, chart_bar, "1H");
                if (Is_Poor_Extreme(hour, at_high: false)) Add_Point(Poi_Kind.Poor_Low, hour.Low, hour.Low, 0, source, now_et, chart_bar, "1H");
            }
            if (_settings.Track_Naked_Pocs && _settings.Naked_Pocs_From_1H && hour.Poc > 0)
                Add_Point(Poi_Kind.Naked_Poc, hour.Poc, hour.Poc, 0, source, now_et, chart_bar, "1H");
        }

        private void Clear_Touched_Points(Input_Bar bar, DateTime bar_time_et)
        {
            decimal clear_distance = _settings.Poi_Clear_Ticks * Tick_Size;
            foreach (var point in _active_points.ToList())
            {
                if (point.Created_Chart_Bar >= 0 && bar.Chart_Bar_Index >= 0 && bar.Chart_Bar_Index <= point.Created_Chart_Bar) continue;
                point.Traded_Low_Since = Math.Min(point.Traded_Low_Since, bar.Low);
                point.Traded_High_Since = Math.Max(point.Traded_High_Since, bar.High);
                switch (point.Kind)
                {
                    case Poi_Kind.Poor_High:
                        if (bar.High >= point.High + clear_distance) Clear_Point(point, bar_time_et, "taken out (auction repaired)");
                        break;
                    case Poi_Kind.Poor_Low:
                        if (bar.Low <= point.Low - clear_distance) Clear_Point(point, bar_time_et, "taken out (auction repaired)");
                        break;
                    case Poi_Kind.Naked_Poc:
                        if (bar.Low <= point.High && bar.High >= point.Low) Clear_Point(point, bar_time_et, "touched");
                        break;
                    case Poi_Kind.Single_Prints:
                        if (point.Traded_Low_Since <= point.Low && point.Traded_High_Since >= point.High) Clear_Point(point, bar_time_et, "filled");
                        break;
                }
            }
        }

        private void Track_Single_Print_Rows(Input_Bar bar, DateTime bar_time_et)
        {
            DateTime session_day = Market_Clock.Globex_Day_Of(bar_time_et);
            if (session_day != _single_print_session_day) { _session_row_periods.Clear(); _single_print_session_day = session_day; }
            DateTime period = Market_Clock.Floor_To_Minutes(bar_time_et, 5);

            void Mark(decimal price)
            {
                price = Round_To_Tick(price);
                if (_session_row_periods.TryGetValue(price, out var known))
                {
                    if (known.last_period != period) _session_row_periods[price] = (known.periods + 1, period);
                }
                else _session_row_periods[price] = (1, period);
            }
            if (bar.Price_Levels != null && bar.Price_Levels.Count > 0) foreach (var level in bar.Price_Levels) Mark(level.Price);
            else for (decimal price = Round_To_Tick(bar.Low); price <= bar.High; price += Tick_Size) Mark(price);
        }

        /// <summary>Runs of consecutive ticks traded in only one 5-minute bar. "Settled" skips rows whose single
        /// bar is one of the last two (that's just the current leg, not a single print yet).</summary>
        private List<(decimal low, decimal high)> Single_Print_Runs(bool only_settled, DateTime latest_period = default)
        {
            var runs = new List<(decimal, decimal)>();
            if (_session_row_periods.Count == 0) return runs;
            var prices = _session_row_periods.Keys.OrderBy(p => p).ToList();
            decimal run_low = 0, previous_price = 0;
            int run_length = 0;
            void Close_Run()
            {
                if (run_length >= _settings.Single_Print_Minimum_Ticks) runs.Add((run_low, previous_price));
                run_length = 0;
            }
            foreach (var price in prices)
            {
                var (periods, last_period) = _session_row_periods[price];
                bool is_single = periods == 1 && (!only_settled || last_period < latest_period.AddMinutes(-5));
                bool continues = run_length > 0 && price - previous_price == Tick_Size;
                if (is_single)
                {
                    if (!continues) { Close_Run(); run_low = price; }
                    run_length++;
                }
                else Close_Run();
                previous_price = price;
            }
            Close_Run();
            return runs;
        }

        #endregion

        // =====================================================================
        #region Order flow zones: high delta, stacked imbalances, big-trade clusters

        private void On_Five_Minute_Close(Five_Minute_Bar five_minute_bar, Input_Bar last_input_bar, Market_Data_Foundation foundation)
        {
            // developing single prints of the current session (rebuilt every 5m)
            _developing_single_prints.Clear();
            if (_settings.Track_Single_Prints)
                foreach (var (low, high) in Single_Print_Runs(only_settled: true, latest_period: five_minute_bar.Start_Et))
                    _developing_single_prints.Add(new Point_Of_Interest
                    {
                        Id = 0, Kind = Poi_Kind.Single_Prints, Low = low, High = high, Is_Developing = true,
                        Source = Short_Phase(five_minute_bar.Phase) + " today", Created_Et = five_minute_bar.Start_Et,
                    });

            // judge follow-through and acceptance on zones that already exist
            foreach (var point in _active_points.ToList())
            {
                if (point.Created_Et >= five_minute_bar.Start_Et.AddMinutes(5)) continue;
                point.Five_Minute_Closes_Since++;
                bool is_order_flow_zone = point.Kind == Poi_Kind.High_Delta_Zone || point.Kind == Poi_Kind.Stacked_Imbalance;

                if (is_order_flow_zone)
                {
                    if (!point.Follow_Through_Judged && point.Five_Minute_Closes_Since >= _settings.Follow_Through_Bars)
                    {
                        point.Follow_Through_Judged = true;
                        decimal move_in_delta_direction = point.Direction > 0 ? point.Traded_High_Since - point.High : point.Low - point.Traded_Low_Since;
                        bool followed_through = move_in_delta_direction >= _settings.Follow_Through_Atr * Math.Max(Tick_Size, point.Zone_Atr);
                        point.Note = followed_through ? "followed through" : "no follow-through";
                        _pending_events.Add(new Poi_Event { Event = "judged", Point = point, Time_Et = five_minute_bar.Start_Et.AddMinutes(5) });
                    }
                    bool closed_through_against = point.Direction > 0
                        ? five_minute_bar.Close < point.Low && five_minute_bar.Delta < 0
                        : five_minute_bar.Close > point.High && five_minute_bar.Delta > 0;
                    if (closed_through_against) Clear_Point(point, five_minute_bar.Start_Et.AddMinutes(5), "closed through with opposite delta");
                }
                else if (point.Kind == Poi_Kind.Big_Trade_Cluster)
                {
                    bool closed_beyond_far_side = point.Side_At_Creation > 0 ? five_minute_bar.Close < point.Low : five_minute_bar.Close > point.High;
                    point.Closes_Beyond_Far_Side = closed_beyond_far_side ? point.Closes_Beyond_Far_Side + 1 : 0;
                    if (point.Closes_Beyond_Far_Side >= _settings.Acceptance_Closes_To_Clear)
                        Clear_Point(point, five_minute_bar.Start_Et.AddMinutes(5), "accepted through");
                }
            }

            // a new high-delta zone from this bar
            decimal absolute_delta = Math.Abs(five_minute_bar.Delta);
            if (_settings.Track_High_Delta_Zones && absolute_delta > 0)
            {
                decimal? adaptive_cutoff = _absolute_delta_baseline.Percentile_Before(five_minute_bar.Phase, five_minute_bar.Globex_Day, _settings.High_Delta_Percentile);
                decimal cutoff;
                if (adaptive_cutoff.HasValue) cutoff = adaptive_cutoff.Value;
                else
                {
                    _recent_absolute_delta.TryGetValue(five_minute_bar.Phase, out var recent_values);
                    cutoff = recent_values != null && recent_values.Count >= 24 ? _settings.High_Delta_Fallback_Multiple * Stats.Median(recent_values) : decimal.MaxValue;
                }
                if (absolute_delta >= cutoff) Add_High_Delta_Zone(five_minute_bar, last_input_bar, foundation);
            }
            _absolute_delta_baseline.Record(five_minute_bar.Phase, five_minute_bar.Globex_Day, absolute_delta);
            if (!_recent_absolute_delta.TryGetValue(five_minute_bar.Phase, out var phase_values)) _recent_absolute_delta[five_minute_bar.Phase] = phase_values = new List<decimal>();
            phase_values.Add(absolute_delta);
            if (phase_values.Count > 100) phase_values.RemoveAt(0);
        }

        /// <summary>The zone is where the delta actually printed: the row with the most delta in the bar's direction,
        /// widened to its neighbours while they carry at least 30% of that.</summary>
        private void Add_High_Delta_Zone(Five_Minute_Bar bar, Input_Bar last_input_bar, Market_Data_Foundation foundation)
        {
            int direction = bar.Delta > 0 ? 1 : -1;
            var rows = bar.Price_Levels.Values.OrderBy(row => row.Price).ToList();
            decimal zone_low, zone_high;
            if (rows.Count > 0)
            {
                int best_index = 0;
                for (int k = 1; k < rows.Count; k++)
                    if (direction * (rows[k].Ask - rows[k].Bid) > direction * (rows[best_index].Ask - rows[best_index].Bid)) best_index = k;
                decimal best_row_delta = direction * (rows[best_index].Ask - rows[best_index].Bid);
                if (best_row_delta <= 0) return;
                int low_index = best_index, high_index = best_index;
                bool Strong(int k) => direction * (rows[k].Ask - rows[k].Bid) >= 0.3m * best_row_delta;
                while (low_index > 0 && rows[low_index].Price - rows[low_index - 1].Price == Tick_Size && Strong(low_index - 1)) low_index--;
                while (high_index < rows.Count - 1 && rows[high_index + 1].Price - rows[high_index].Price == Tick_Size && Strong(high_index + 1)) high_index++;
                zone_low = rows[low_index].Price;
                zone_high = rows[high_index].Price;
            }
            else { zone_low = bar.Low; zone_high = bar.High; }   // no footprint: the whole bar

            if (_active_points.Any(p => p.Kind == Poi_Kind.High_Delta_Zone && p.Direction == direction && p.Low <= zone_high && zone_low <= p.High)) return;
            var point = Add_Point(Poi_Kind.High_Delta_Zone, zone_low, zone_high, direction,
                                  Short_Phase(bar.Phase) + " " + bar.Start_Et.ToString("HH:mm", CultureInfo.InvariantCulture),
                                  bar.Start_Et.AddMinutes(5), last_input_bar.Chart_Bar_Index, "", bar.Close);
            point.Zone_Atr = bar.Atr;
            point.Traded_Low_Since = bar.Low;
            point.Traded_High_Since = bar.High;
            point.Five_Minute_Closes_Since = 0;
        }

        private void Add_Stacked_Imbalance_Zone(Stacked_Imbalance stack, Input_Bar bar, DateTime bar_time_et, Market_Data_Foundation foundation)
        {
            // one zone per area: a new stack overlapping an active one on the same side doesn't add clutter
            if (_active_points.Any(p => p.Kind == Poi_Kind.Stacked_Imbalance && p.Direction == stack.Direction && p.Low <= stack.High_Price && stack.Low_Price <= p.High)) return;
            var point = Add_Point(Poi_Kind.Stacked_Imbalance, stack.Low_Price, stack.High_Price, stack.Direction,
                                  Short_Phase(Market_Clock.Phase_Of(bar_time_et)) + " " + bar_time_et.ToString("HH:mm", CultureInfo.InvariantCulture),
                                  bar_time_et, bar.Chart_Bar_Index, $"{stack.Rows} rows", bar.Close);
            point.Zone_Atr = foundation.Last_Five_Minute_Bar?.Atr ?? 0;
            point.Traded_Low_Since = bar.Low;
            point.Traded_High_Since = bar.High;
        }

        private void Look_For_Big_Trade_Cluster(Input_Bar bar, DateTime bar_time_et, Market_Data_Foundation foundation)
        {
            decimal cluster_width = _settings.Big_Trade_Cluster_Width_Ticks * Tick_Size;
            DateTime window_start_utc = bar.Time_Utc.AddMinutes(-_settings.Big_Trade_Cluster_Window_Minutes);
            var recent_prints = foundation.Recent_Big_Trades.Where(print => print.Time_Utc >= window_start_utc).ToList();
            foreach (var new_print in bar.Big_Trades)
            {
                var nearby_prints = recent_prints.Where(print => Math.Abs(print.Price - new_print.Price) <= cluster_width).ToList();
                if (nearby_prints.Count < _settings.Big_Trade_Cluster_Prints) continue;
                decimal cluster_low = nearby_prints.Min(print => print.Price), cluster_high = nearby_prints.Max(print => print.Price);
                if (_active_points.Any(p => p.Kind == Poi_Kind.Big_Trade_Cluster && p.Low <= cluster_high + cluster_width && cluster_low - cluster_width <= p.High)) continue;
                decimal buy_volume = nearby_prints.Where(print => print.Direction > 0).Sum(print => print.Volume);
                decimal sell_volume = nearby_prints.Where(print => print.Direction < 0).Sum(print => print.Volume);
                int direction = buy_volume > sell_volume * 1.5m ? 1 : sell_volume > buy_volume * 1.5m ? -1 : 0;
                Add_Point(Poi_Kind.Big_Trade_Cluster, cluster_low, cluster_high, direction,
                          Short_Phase(Market_Clock.Phase_Of(bar_time_et)) + " " + bar_time_et.ToString("HH:mm", CultureInfo.InvariantCulture),
                          bar_time_et, bar.Chart_Bar_Index, $"{nearby_prints.Count} prints, {buy_volume:0} buy / {sell_volume:0} sell", bar.Close);
            }
        }

        #endregion

        // =====================================================================
        #region Queries for the panel

        public List<Point_Of_Interest> Nearest_Above(decimal price, int how_many) =>
            All_Visible_Points.Where(p => p.Low > price).OrderBy(p => p.Low - price).Take(how_many).ToList();

        public List<Point_Of_Interest> Nearest_Below(decimal price, int how_many) =>
            All_Visible_Points.Where(p => p.High < price).OrderBy(p => price - p.High).Take(how_many).ToList();

        /// <summary>Points price is sitting on right now (inside the zone, or within the tolerance of a line).</summary>
        public List<Point_Of_Interest> Points_At(decimal price, decimal tolerance) =>
            All_Visible_Points.Where(p => p.Distance_From(price) <= tolerance).ToList();

        public static string What_To_Watch(Point_Of_Interest point)
        {
            switch (point.Kind)
            {
                case Poi_Kind.Poor_High:
                case Poi_Kind.Poor_Low: return "unfinished auction: watch for it to be completed (taken out) or rejected";
                case Poi_Kind.Single_Prints: return "thin area: price tends to move fast through it or reject at its edge";
                case Poi_Kind.Naked_Poc: return "untested value: price is often drawn to it, watch the reaction";
                case Poi_Kind.High_Delta_Zone:
                case Poi_Kind.Stacked_Imbalance:
                    return point.Note == "no follow-through" ? "aggression here didn't follow through (absorbed): watch for a reversal"
                         : point.Direction > 0 ? "buyers were aggressive here: support if it holds" : "sellers were aggressive here: resistance if it holds";
                case Poi_Kind.Big_Trade_Cluster: return "big players traded here: watch whether it holds or gets accepted through";
                default: return "";
            }
        }

        #endregion
    }
}
