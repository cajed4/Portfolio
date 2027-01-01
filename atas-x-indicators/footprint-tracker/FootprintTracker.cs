// Footprint Tracker - ATAS X indicator for the footprint chart (display only: places NO orders, gives no entries, stops, targets or trade ideas).
//
// It marks real swing highs and lows where one of two things happened, outlines the footprint rows, then follows whether that price holds:
//   Absorption (yellow)   one side pushed into the high or low much harder than normal (or with one very big trade), and price stopped anyway
//   Exhaustion (blue)     price still made the high or low, but with half or less of the contracts from earlier in the same move, and stopped
// "Stopped" = at least one more candle without a new high or low, and a close back off it. So a solid mark comes a candle or two after the turn.
// A mark at a low is about sellers, a mark at a high is about buyers. Point at a mark to read exactly why it is there.
// Dashed = still building, can disappear. Solid = confirmed, never moves or disappears; it only fades if price closes past it.
// Heavy and thin are always measured against the recent candles on the same chart, so it works on NQ and MNQ, day and night.
// Big trades come from ATAS's own cumulative trades; the last few days are loaded, older candles are judged without them.
// Built for 1- to 3-minute footprints.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using System.Linq;
using ATAS.DataFeedsCore;
using ATAS.Indicators;
using OFT.Rendering.Context;
using OFT.Rendering.Tools;
using TradeDirection = ATAS.Indicators.TradeDirection;

namespace CustomIndicators
{
    public enum FootprintStatusCorner { Top_Left, Top_Right, Bottom_Left, Bottom_Right }

    // =========================================================================
    #region Engine (no ATAS types, so it can be tested on its own)

    public enum Footprint_Read_Kind { Absorption, Exhaustion }
    public enum Footprint_Read_State { Holding, Broken, Expired, Replaced }

    public struct Footprint_Row { public decimal Price, Bid, Ask, Volume; }

    public struct Footprint_Print { public int Side; public decimal Price, Volume; }      // Side: +1 buy, -1 sell

    public class Footprint_Bar
    {
        public int Bar;
        public DateTime Time_Et;
        public decimal Open, High, Low, Close, Volume, Delta;
        public List<Footprint_Row> Rows = new List<Footprint_Row>();        // sorted by price, low to high
        public List<Footprint_Print> Prints = new List<Footprint_Print>();  // the big single trades inside this candle
        public decimal Push_High, Push_Low, Normal_Range;                   // filled in by the engine: contracts pushed into the high and into the low
        public decimal Range => High - Low;
    }

    public class Footprint_Read
    {
        public Footprint_Read_Kind Kind;
        public int Side;                            // +1 buyers were absorbed / ran out (at a high), -1 sellers were (at a low)
        public int Bar, Confirmed_Bar = -1;         // Bar = the candle that made the high or low, Confirmed_Bar = the candle that showed price had stopped
        public DateTime Time_Et;
        public decimal Block_High, Block_Low;       // the rows on the footprint where most of it traded
        public decimal Edge;                        // the high (or low) that has to hold
        public decimal Contracts;                   // the pushing side's contracts into the edge
        public decimal Zone_Points;                 // how close to the edge those contracts were counted
        public decimal Times_Normal;                // against the same part of a normal candle
        public decimal Contracts_Before;            // exhaustion: the strongest push earlier in the same move
        public decimal Big_Print, Big_Print_Price;  // the biggest single trade of the pushing side in there (0 = none big enough)
        public decimal Points_Back;                 // how far price had closed back from the edge when it was confirmed
        public decimal Move_Points;                 // size of the move that led into the edge
        public decimal Normal_Range;                // a normal candle at that moment
        public List<string> Level_Names = new List<string>();
        public Footprint_Read_State State = Footprint_Read_State.Holding;
        public int End_Bar = -1, Tests;
        public decimal Best_Move;                   // furthest price got away from the edge since
        public bool Price_Left;

        public string Pushing_Side => Side > 0 ? "Buyers" : "Sellers";
        public string Level_Text => Level_Names.Count == 0 ? "" : Level_Names[0] + (Level_Names.Count > 1 ? $" +{Level_Names.Count - 1}" : "");
    }

    // Works in two steps, the way the footprint is read by eye:
    //   1) a candle makes a real swing high or low, and one side pushed into it unusually hard (absorption) or with much less than earlier in the move (exhaustion)
    //   2) price then has to stop: at least one more candle without a new high or low, and a close back off the edge
    public class Footprint_Engine
    {
        // ---- rules. Every size is measured against what is normal on this chart right now, so NQ, MNQ, New York and Asia all judge themselves.
        public bool Find_Absorption = true, Find_Exhaustion = true;
        public int Normal_Bars = 30;
        public int Swing_Bars = 20;                         // a real swing: the high or low of this many candles...
        public decimal Swing_Move = 3.0m;                   // ...or the end of a move this big (in normal candles), so a higher low after a big drop counts too
        public int Big_Swing_Bars = 60;                     // a high or low this big needs less to count
        public decimal Zone_Share_Of_Range = 0.5m;          // the push is counted over the last half of a normal candle into the edge
        public decimal Heavy_Top_Percent = 15m;             // among the hardest this % of recent pushes into a candle's edge
        public decimal Big_Swing_Top_Percent = 20m;         // ...or this % at a big swing
        public decimal Heavy_Times_Normal = 1.3m;           // and at least this much against a normal push
        public decimal Big_Print_Day = 100m, Big_Print_Night = 50m;     // one trade this size into a swing counts as a hard push too (day = 8 AM to 5 PM ET, 0 = off)
        public decimal Pushing_Share = 0.4m;                // the pushing side has to be at least this share of what traded there
        public decimal Close_Back_Share = 0.5m;             // price has to close this far off the edge (share of a normal candle)
        public int Confirm_Within = 2;                      // ...within this many candles after the high or low
        public decimal Exhaustion_Push = 2.0m;              // the move that runs out, in normal candles
        public decimal Exhaustion_Fade = 0.5m;              // contracts into the edge against the strongest push earlier in that move
        public int Track_Bars = 60;                         // stop following a read after this many candles
        public decimal Level_Tolerance_Points = 4m;
        public bool Only_At_Levels = false;
        public decimal Tick_Size = 0.25m;
        public readonly Footprint_Levels Levels = new Footprint_Levels();

        public readonly List<Footprint_Bar> Bars = new List<Footprint_Bar>();
        public readonly List<Footprint_Read> Reads = new List<Footprint_Read>();
        public readonly List<Footprint_Read> Waiting = new List<Footprint_Read>();     // step 1 done, step 2 not yet

        private struct Bar_Normal { public decimal Range, Push_High, Push_Low; }
        private readonly List<Bar_Normal> _normals = new List<Bar_Normal>();
        private decimal _normal_range, _normal_push;
        private List<decimal> _pushes_big_to_small = new List<decimal>();

        // ------------------------------------------------------------------ closed candles

        // hands back the reads that were confirmed by this candle
        public List<Footprint_Read> Add_Closed_Bar(Footprint_Bar bar)
        {
            Levels.Start_Bar(bar);                                              // the levels as they stood before this candle
            Follow_Reads(bar);
            var confirmed = Check_Waiting(bar);
            foreach (var read in confirmed) Keep(read);
            Measure_Pushes(bar);
            Bars.Add(bar);
            Waiting.AddRange(Look_At_Last_Bar());
            Remember_Normal(bar);
            Levels.Add_Bar(bar);
            return confirmed;
        }

        // what is building right now: closed candles still waiting for price to stop, and the forming candle itself. Nothing is kept.
        public List<Footprint_Read> Look_At_Forming_Bar(Footprint_Bar bar)
        {
            var building = Waiting.Where(r => !Goes_Past(bar, r)).ToList();
            Measure_Pushes(bar);
            Bars.Add(bar);
            try { building.AddRange(Look_At_Last_Bar()); }
            finally { Bars.RemoveAt(Bars.Count - 1); }
            // only while price is off the edge; a candle sitting on its low is still selling, not absorbed
            return building.Where(r => Points_Back(bar, r) >= 0.35m * r.Normal_Range).ToList();
        }

        private static bool Goes_Past(Footprint_Bar bar, Footprint_Read read) => read.Side > 0 ? bar.High > read.Edge : bar.Low < read.Edge;
        private static decimal Points_Back(Footprint_Bar bar, Footprint_Read read) => read.Side > 0 ? read.Edge - bar.Close : bar.Close - read.Edge;

        private List<Footprint_Read> Check_Waiting(Footprint_Bar bar)
        {
            var confirmed = new List<Footprint_Read>();
            foreach (var read in Waiting.ToList())
            {
                bool stopped = !Goes_Past(bar, read);
                if (stopped && Points_Back(bar, read) >= Close_Back_Share * read.Normal_Range)
                {
                    read.Confirmed_Bar = bar.Bar;
                    read.Points_Back = Points_Back(bar, read);
                    read.Best_Move = Math.Max(0, read.Side > 0 ? read.Edge - bar.Low : bar.High - read.Edge);
                    confirmed.Add(read);
                }
                if (read.Confirmed_Bar >= 0 || !stopped || bar.Bar - read.Bar >= Confirm_Within) Waiting.Remove(read);
            }
            return confirmed;
        }

        private void Keep(Footprint_Read read)
        {
            // the same price turning again right after is one read, not a stack of marks
            var previous = Reads.LastOrDefault(r => r.Kind == read.Kind && r.Side == read.Side && r.State == Footprint_Read_State.Holding);
            if (previous != null && read.Bar - previous.Bar <= 3 && read.Block_Low <= previous.Block_High && read.Block_High >= previous.Block_Low)
            {
                previous.State = Footprint_Read_State.Replaced;
                previous.End_Bar = read.Bar;
            }
            Reads.Add(read);
        }

        private void Follow_Reads(Footprint_Bar bar)
        {
            for (int k = Reads.Count - 1; k >= 0 && bar.Bar - Reads[k].Bar <= Track_Bars + 5; k--)
            {
                var read = Reads[k];
                if (read.State != Footprint_Read_State.Holding) continue;
                if (Points_Back(bar, read) < 0) { read.State = Footprint_Read_State.Broken; read.End_Bar = bar.Bar; continue; }      // closed past it
                if (bar.Bar - read.Bar >= Track_Bars) { read.State = Footprint_Read_State.Expired; read.End_Bar = bar.Bar; continue; }
                bool in_block = read.Side > 0 ? bar.High >= read.Block_Low : bar.Low <= read.Block_High;
                if (in_block && read.Price_Left) { read.Tests++; read.Price_Left = false; }
                else if (!in_block) read.Price_Left = true;
                read.Best_Move = Math.Max(read.Best_Move, read.Side > 0 ? read.Edge - bar.Low : bar.High - read.Edge);
            }
        }

        // ------------------------------------------------------------------ what is normal

        private void Measure_Pushes(Footprint_Bar bar)
        {
            bar.Normal_Range = _normals.Count > 0 ? _normal_range : Math.Max(Tick_Size, bar.Range);
            decimal zone = Zone_Share_Of_Range * bar.Normal_Range;
            bar.Push_High = Side_Volume(bar, 1, bar.High - zone, bar.High);
            bar.Push_Low = Side_Volume(bar, -1, bar.Low, bar.Low + zone);
        }

        private void Remember_Normal(Footprint_Bar bar)
        {
            decimal lately = Volume_Lately();
            _normals.Add(new Bar_Normal { Range = Math.Max(Tick_Size, bar.Range), Push_High = bar.Push_High / lately, Push_Low = bar.Push_Low / lately });
            if (_normals.Count > Normal_Bars) _normals.RemoveAt(0);
            _normal_range = _normals.Average(n => n.Range);
            // pushes are ranked against each other: night candles vary a lot and New York candles much less, so a fixed "2x normal" would favor the night
            _pushes_big_to_small = _normals.SelectMany(n => new[] { n.Push_High, n.Push_Low }).OrderByDescending(p => p).ToList();
            _normal_push = _pushes_big_to_small.Average();
        }

        // sizes are taken against the volume of the last 5 candles (the current one included), so 10 AM is not judged by the 9:30 open
        private decimal Volume_Lately()
        {
            decimal total = 0;
            int count = 0;
            for (int k = Bars.Count - 1; k >= 0 && count < 5; k--, count++) total += Bars[k].Volume;
            return Math.Max(1m, total / Math.Max(1, count));
        }

        private static decimal Side_Volume(Footprint_Bar bar, int side, decimal low, decimal high)
        {
            decimal total = 0;
            foreach (var row in bar.Rows)
                if (row.Price >= low && row.Price <= high) total += side > 0 ? row.Ask : row.Bid;
            return total;
        }

        // ------------------------------------------------------------------ step 1: the candle that makes the high or low

        private List<Footprint_Read> Look_At_Last_Bar()
        {
            var found = new List<Footprint_Read>();
            if (_normals.Count < Math.Min(10, Normal_Bars) || Bars.Count <= Swing_Bars || Bars[Bars.Count - 1].Rows.Count == 0) return found;
            foreach (int side in new[] { -1, 1 })
            {
                var read = Look_At_Push(side);
                if (read == null) continue;
                read.Level_Names = Levels.Names_Near(side, read.Edge, read.Block_Low, read.Block_High, Level_Tolerance_Points, Tick_Size);
                if (!Only_At_Levels || read.Level_Names.Count > 0) found.Add(read);
            }
            return found;
        }

        private bool Is_Swing(int side, int candles)
        {
            int last = Bars.Count - 1;
            for (int k = last - 1; k >= 0 && k >= last - candles; k--)
                if (side > 0 ? Bars[k].High > Bars[last].High : Bars[k].Low < Bars[last].Low) return false;
            return true;
        }

        // where the move into this edge started: the furthest point the other way in the last candles
        private (int start, decimal points, bool still_going) Move_Into_Edge(int side)
        {
            int last = Bars.Count - 1, first = Math.Max(0, last - Swing_Bars), start = first;
            for (int k = first; k <= last; k++) if (side > 0 ? Bars[k].Low < Bars[start].Low : Bars[k].High > Bars[start].High) start = k;
            bool still_going = true;
            for (int k = start; k < last; k++) if (side > 0 ? Bars[k].High > Bars[last].High : Bars[k].Low < Bars[last].Low) still_going = false;
            return (start, side > 0 ? Bars[last].High - Bars[start].Low : Bars[start].High - Bars[last].Low, still_going);
        }

        private Footprint_Read Look_At_Push(int side)
        {
            var last = Bars[Bars.Count - 1];
            var (start, move, still_going) = Move_Into_Edge(side);
            if (!Is_Swing(side, Swing_Bars) && !(still_going && move >= Swing_Move * _normal_range)) return null;

            decimal zone = Zone_Share_Of_Range * _normal_range, edge = side > 0 ? last.High : last.Low;
            decimal zone_low = side > 0 ? edge - zone : edge, zone_high = side > 0 ? edge : edge + zone;
            decimal pushed = side > 0 ? last.Push_High : last.Push_Low, other = Side_Volume(last, -side, zone_low, zone_high);
            if (pushed <= 0 || _normal_push <= 0) return null;
            decimal push = pushed / Volume_Lately(), times_normal = push / _normal_push;

            decimal big_size = last.Time_Et.Hour >= 8 && last.Time_Et.Hour < 17 ? Big_Print_Day : Big_Print_Night;
            var big_print = last.Prints.Where(p => p.Side == side && p.Volume >= big_size && p.Price >= zone_low && p.Price <= zone_high).OrderByDescending(p => p.Volume).FirstOrDefault();
            bool has_big_print = big_size > 0 && big_print.Volume > 0;

            // Absorption, step 1: a much harder push than normal, or one very big trade, right into the high or low
            decimal top_percent = Is_Swing(side, Big_Swing_Bars) ? Math.Max(Heavy_Top_Percent, Big_Swing_Top_Percent) : Heavy_Top_Percent;
            bool heavy = _pushes_big_to_small.Count(p => p >= push) <= _pushes_big_to_small.Count * top_percent / 100m
                && times_normal >= Heavy_Times_Normal && pushed >= Pushing_Share * (pushed + other);

            // Exhaustion, step 1: price still got there, but with much less behind it than earlier in the same move
            decimal strongest_before = 0, delta_before = 0;
            for (int k = start; k < Bars.Count - 1; k++)
            {
                strongest_before = Math.Max(strongest_before, side > 0 ? Bars[k].Push_High : Bars[k].Push_Low);
                delta_before += Bars[k].Delta;
            }
            bool ran_out = still_going && start <= Bars.Count - 3 && move >= Exhaustion_Push * _normal_range && side * delta_before > 0
                && pushed <= Exhaustion_Fade * strongest_before && times_normal < Heavy_Times_Normal;

            bool absorption = heavy || has_big_print;
            if (absorption ? !Find_Absorption : !(ran_out && Find_Exhaustion)) return null;
            var (block_low, block_high) = Where_Most_Traded(last, side, zone_low, zone_high, 0.6m * pushed);
            return new Footprint_Read
            {
                Kind = absorption ? Footprint_Read_Kind.Absorption : Footprint_Read_Kind.Exhaustion, Side = side, Bar = last.Bar, Time_Et = last.Time_Et, Edge = edge,
                Block_Low = block_low, Block_High = block_high, Contracts = pushed, Zone_Points = zone, Times_Normal = times_normal, Contracts_Before = strongest_before,
                Big_Print = has_big_print ? big_print.Volume : 0, Big_Print_Price = has_big_print ? big_print.Price : 0, Move_Points = move, Normal_Range = _normal_range
            };
        }

        // the fewest rows in a row that hold this many of the pushing side's contracts: that is what gets outlined
        private static (decimal low, decimal high) Where_Most_Traded(Footprint_Bar bar, int side, decimal zone_low, decimal zone_high, decimal wanted)
        {
            var rows = bar.Rows.Where(r => r.Price >= zone_low && r.Price <= zone_high).ToList();
            decimal best_low = rows[0].Price, best_high = rows[rows.Count - 1].Price, sum = 0;
            int first = 0;
            for (int k = 0; k < rows.Count; k++)
            {
                sum += side > 0 ? rows[k].Ask : rows[k].Bid;
                while (first < k && sum - (side > 0 ? rows[first].Ask : rows[first].Bid) >= wanted) { sum -= side > 0 ? rows[first].Ask : rows[first].Bid; first++; }
                if (sum >= wanted && rows[k].Price - rows[first].Price < best_high - best_low) { best_low = rows[first].Price; best_high = rows[k].Price; }
            }
            return (best_low, best_high);
        }
    }

    #endregion

    // =========================================================================
    #region Key levels (only used to name where a read happened; same levels as Big Trades At Levels)

    public class Footprint_Levels
    {
        public int Value_Area_Percent = 70;
        private const int Four_Hours = 240, One_Hour = 60;

        private class Profile
        {
            public int Period_Minutes;
            public DateTime Key = DateTime.MinValue;
            public decimal High, Low;
            public readonly Dictionary<decimal, decimal> Volume_By_Price = new Dictionary<decimal, decimal>();
            public string Done_Label;
            public decimal Done_Vah, Done_Val, Done_Poc, Done_Mid;
        }

        private readonly Profile _hour = new Profile { Period_Minutes = One_Hour }, _four_hour = new Profile { Period_Minutes = Four_Hours };
        private readonly Dictionary<decimal, decimal> _session_volume = new Dictionary<decimal, decimal>(), _week_volume = new Dictionary<decimal, decimal>();
        private readonly Dictionary<string, decimal> _opens = new Dictionary<string, decimal>();
        private DateTime _now_et, _session_key = DateTime.MinValue, _week_key = DateTime.MinValue, _high_set_et, _low_set_et;
        private bool _session_has_bars, _overnight_has_bars, _has_prior_day, _has_prior_week;
        private decimal _session_high, _session_low, _overnight_high, _overnight_low, _rth_close, _vwap_price_volume, _vwap_volume;
        private decimal _prior_high, _prior_low, _prior_vah, _prior_val, _prior_poc, _prior_rth_close, _prior_week_vah, _prior_week_val, _prior_week_poc;
        private List<(string name, decimal price)> _built;                  // built only when a read needs them

        public void Start_Bar(Footprint_Bar bar)
        {
            _now_et = bar.Time_Et;
            _built = null;
            Roll_Session();
            Roll(_hour); Roll(_four_hour);
            Roll_Week();
            Capture_Open("Globex open", 18, 0, bar.Open);
            Capture_Open("8 PM open", 20, 0, bar.Open);
            Capture_Open("Midnight open", 0, 0, bar.Open);
            Capture_Open("9:30 open", 9, 30, bar.Open);
            Capture_Open("10 AM open", 10, 0, bar.Open);
        }

        // closest first. A level counts when it is inside the block or edge, or within the tolerance of it
        public List<string> Names_Near(int side, decimal edge, decimal block_low, decimal block_high, decimal tolerance, decimal tick_size)
        {
            if (_built == null) _built = Build(tick_size);
            decimal low = Math.Min(edge, block_low), high = Math.Max(edge, block_high);
            var names = _built.Select(l => (l.name, distance: l.price < low ? low - l.price : l.price > high ? l.price - high : 0m))
                         .Where(l => l.distance <= tolerance).OrderBy(l => l.distance).Select(l => l.name).ToList();
            // a fresh high or low of the day is the most important place on the chart, so it goes first
            if (_session_has_bars && (side > 0 ? edge >= _session_high : edge <= _session_low))
            {
                names.Remove(side > 0 ? "Day high" : "Day low");
                names.Insert(0, side > 0 ? "Day high" : "Day low");
            }
            return names;
        }

        public void Add_Bar(Footprint_Bar bar)
        {
            _built = null;
            foreach (var map in new[] { _session_volume, _week_volume, _hour.Volume_By_Price, _four_hour.Volume_By_Price })
            {
                if (bar.Rows.Count == 0) { map.TryGetValue(bar.Close, out var sum); map[bar.Close] = sum + bar.Volume; }
                foreach (var row in bar.Rows) { map.TryGetValue(row.Price, out var sum); map[row.Price] = sum + row.Volume; }
            }
            foreach (var profile in new[] { _hour, _four_hour })
            {
                bool first = profile.High == 0 && profile.Low == 0;
                profile.High = first ? bar.High : Math.Max(profile.High, bar.High);
                profile.Low = first ? bar.Low : Math.Min(profile.Low, bar.Low);
            }
            if (!_session_has_bars || bar.High > _session_high) { _session_high = bar.High; _high_set_et = bar.Time_Et; }
            if (!_session_has_bars || bar.Low < _session_low) { _session_low = bar.Low; _low_set_et = bar.Time_Et; }
            _session_has_bars = true;
            _vwap_price_volume += (bar.High + bar.Low + bar.Close) / 3m * bar.Volume;
            _vwap_volume += bar.Volume;
            if (Is_Day_Session(bar.Time_Et)) _rth_close = bar.Close;
            else if (bar.Time_Et.Hour >= 18 || bar.Time_Et.Hour < 10)
            {
                _overnight_high = _overnight_has_bars ? Math.Max(_overnight_high, bar.High) : bar.High;
                _overnight_low = _overnight_has_bars ? Math.Min(_overnight_low, bar.Low) : bar.Low;
                _overnight_has_bars = true;
            }
        }

        private static bool Is_Day_Session(DateTime time_et) => time_et.TimeOfDay >= new TimeSpan(9, 30, 0) && time_et.TimeOfDay < new TimeSpan(16, 0, 0);

        private void Roll_Session()
        {
            DateTime key = _now_et.AddHours(6).Date;                        // the Globex day starts at 6 PM
            if (key == _session_key) return;
            if (_session_has_bars)
            {
                (_prior_vah, _prior_val, _prior_poc) = Value_Area(_session_volume);
                _prior_high = _session_high; _prior_low = _session_low; _prior_rth_close = _rth_close;
                _has_prior_day = _prior_poc > 0;
            }
            _session_key = key;
            _session_has_bars = _overnight_has_bars = false;
            _session_volume.Clear(); _opens.Clear();
            _vwap_price_volume = _vwap_volume = _rth_close = 0;
            _hour.Done_Label = null;
        }

        private void Roll(Profile profile)
        {
            DateTime anchor = _now_et.AddHours(6).Date.AddHours(-6);
            DateTime key = anchor.AddMinutes((int)((_now_et - anchor).TotalMinutes / profile.Period_Minutes) * profile.Period_Minutes);
            if (key == profile.Key) return;
            // the last hour before the 6 PM open belongs to the old session, so it is not carried into the new one
            if (profile.Volume_By_Price.Count > 0 && (profile.Period_Minutes >= Four_Hours || profile.Key >= anchor))
            {
                (profile.Done_Vah, profile.Done_Val, profile.Done_Poc) = Value_Area(profile.Volume_By_Price);
                profile.Done_Mid = (profile.High + profile.Low) / 2m;
                profile.Done_Label = profile.Key.ToString("h tt", CultureInfo.InvariantCulture);
            }
            profile.Key = key;
            profile.Volume_By_Price.Clear();
            profile.High = profile.Low = 0;
        }

        private void Roll_Week()
        {
            DateTime day = _now_et.AddHours(6).Date, key = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
            if (key == _week_key) return;
            if (_week_volume.Count > 0)
            {
                (_prior_week_vah, _prior_week_val, _prior_week_poc) = Value_Area(_week_volume);
                _has_prior_week = _prior_week_poc > 0;
            }
            _week_key = key;
            _week_volume.Clear();
        }

        private void Capture_Open(string name, int hour, int minute, decimal price)
        {
            if (_opens.ContainsKey(name)) return;
            var open_time = _now_et.Date.AddHours(hour).AddMinutes(minute);
            if (hour >= 18 && _now_et.Hour < 18) open_time = open_time.AddDays(-1);
            if (_now_et >= open_time && _now_et < open_time.AddMinutes(30)) _opens[name] = price;
        }

        private (decimal vah, decimal val, decimal poc) Value_Area(Dictionary<decimal, decimal> volume_by_price)
        {
            if (volume_by_price.Count == 0) return (0, 0, 0);
            var levels = volume_by_price.OrderBy(p => p.Key).ToList();
            int poc = 0;
            for (int k = 1; k < levels.Count; k++) if (levels[k].Value > levels[poc].Value) poc = k;
            decimal target = levels.Sum(l => l.Value) * Value_Area_Percent / 100m, included = levels[poc].Value;
            int low = poc, high = poc;
            while (included < target && (low > 0 || high < levels.Count - 1))
            {
                decimal above = high < levels.Count - 1 ? levels[high + 1].Value : -1, below = low > 0 ? levels[low - 1].Value : -1;
                if (above >= below) { high++; included += above; } else { low--; included += below; }
            }
            return (levels[high].Key, levels[low].Key, levels[poc].Key);
        }

        private List<(string name, decimal price)> Build(decimal tick_size)
        {
            var levels = new List<(string name, decimal price)>();
            void Add(string name, decimal price) { if (price > 0) levels.Add((name, tick_size > 0 ? Math.Round(price / tick_size) * tick_size : price)); }
            void Value(string source, (decimal vah, decimal val, decimal poc) area) { Add(source + " VAH", area.vah); Add(source + " VAL", area.val); Add(source + " POC", area.poc); }

            Value("Session", Value_Area(_session_volume));
            if (_session_key > _week_key) Value("Weekly", Value_Area(_week_volume));        // on Mondays the week and the session are the same profile
            if (_has_prior_day) Value("Prior day", (_prior_vah, _prior_val, _prior_poc));
            if (_has_prior_week) Value("Prior week", (_prior_week_vah, _prior_week_val, _prior_week_poc));
            if (_four_hour.Done_Label != null) { Value("4H " + _four_hour.Done_Label, (_four_hour.Done_Vah, _four_hour.Done_Val, _four_hour.Done_Poc)); Add("4H mid", _four_hour.Done_Mid); }
            if (_hour.Done_Label != null) Value("1H " + _hour.Done_Label, (_hour.Done_Vah, _hour.Done_Val, _hour.Done_Poc));
            foreach (var open in _opens) Add(open.Key, open.Value);
            if (_session_has_bars)
            {
                if ((_now_et - _high_set_et).TotalMinutes >= 15) Add("Day high", _session_high);
                if ((_now_et - _low_set_et).TotalMinutes >= 15) Add("Day low", _session_low);
            }
            if (_has_prior_day) { Add("Prior day high", _prior_high); Add("Prior day low", _prior_low); Add("Prior RTH close", _prior_rth_close); }
            if (_overnight_has_bars && _now_et.TimeOfDay >= new TimeSpan(9, 30, 0) && _now_et.Hour < 18) { Add("Overnight high", _overnight_high); Add("Overnight low", _overnight_low); }
            if (_vwap_volume > 0) Add("VWAP", _vwap_price_volume / _vwap_volume);
            return levels;
        }
    }

    #endregion

    // =========================================================================
    [DisplayName("Footprint Tracker")]
    public class FootprintTracker : Indicator
    {
        #region Settings

        private readonly Footprint_Engine _settings = new Footprint_Engine();       // holds the rule settings; every recalculation starts a fresh engine from it
        private void Set<T>(ref T field, T value) { field = value; RecalculateValues(); }

        [Display(Name = "Track absorption", GroupName = "01. What to track", Order = 1)]
        public bool Find_Absorption { get => _settings.Find_Absorption; set => Set(ref _settings.Find_Absorption, value); }
        [Display(Name = "Track exhaustion", GroupName = "01. What to track", Order = 2)]
        public bool Find_Exhaustion { get => _settings.Find_Exhaustion; set => Set(ref _settings.Find_Exhaustion, value); }
        [Display(Name = "Only at key levels", GroupName = "01. What to track", Order = 3)]
        public bool Only_At_Levels { get => _settings.Only_At_Levels; set => Set(ref _settings.Only_At_Levels, value); }
        [Display(Name = "Level tolerance (points)", GroupName = "01. What to track", Order = 4), Range(0, 50)]
        public decimal Level_Tolerance_Points { get => _settings.Level_Tolerance_Points; set => Set(ref _settings.Level_Tolerance_Points, Math.Max(0, value)); }
        [Display(Name = "Show it while it is building (dashed)", GroupName = "01. What to track", Order = 5)]
        public bool Show_Forming { get; set; } = true;

        // names differ from earlier versions on purpose where the default changed, so old saved values do not override the new rules
        [Display(Name = "Swing: high or low of this many candles", GroupName = "02. How strict", Order = 1), Range(3, 200)]
        public int Turn_Candles { get => _settings.Swing_Bars; set => Set(ref _settings.Swing_Bars, Math.Max(3, value)); }
        [Display(Name = "Swing: or the end of a move this big (x normal candle)", GroupName = "02. How strict", Order = 2), Range(1.0, 50.0)]
        public decimal Swing_Move { get => _settings.Swing_Move; set => Set(ref _settings.Swing_Move, value); }
        [Display(Name = "Absorption: top % of recent pushes (lower = fewer)", GroupName = "02. How strict", Order = 3), Range(1, 50)]
        public decimal Absorption_Top_Share { get => _settings.Heavy_Top_Percent; set => Set(ref _settings.Heavy_Top_Percent, Math.Max(0, value)); }
        [Display(Name = "Absorption: at least this many x a normal push", GroupName = "02. How strict", Order = 4), Range(1.0, 10.0)]
        public decimal Heavy_Times_Normal { get => _settings.Heavy_Times_Normal; set => Set(ref _settings.Heavy_Times_Normal, value); }
        [Display(Name = "Absorption: or one trade this big, 8 AM to 5 PM (0 = off)", GroupName = "02. How strict", Order = 5), Range(0, 100000)]
        public decimal Big_Print_Day { get => _settings.Big_Print_Day; set => Set(ref _settings.Big_Print_Day, Math.Max(0, value)); }
        [Display(Name = "Absorption: or one trade this big, overnight (0 = off)", GroupName = "02. How strict", Order = 6), Range(0, 100000)]
        public decimal Big_Print_Night { get => _settings.Big_Print_Night; set => Set(ref _settings.Big_Print_Night, Math.Max(0, value)); }
        [Display(Name = "Exhaustion: move at least (x normal candle)", GroupName = "02. How strict", Order = 7), Range(1.0, 10.0)]
        public decimal Exhaustion_Push { get => _settings.Exhaustion_Push; set => Set(ref _settings.Exhaustion_Push, value); }
        [Display(Name = "Exhaustion: contracts left at most (x the move's strongest, lower = fewer)", GroupName = "02. How strict", Order = 8), Range(0.05, 1.0)]
        public decimal Exhaustion_Left { get => _settings.Exhaustion_Fade; set => Set(ref _settings.Exhaustion_Fade, value); }
        [Display(Name = "Price must close back (x normal candle)", GroupName = "02. How strict", Order = 9), Range(0.0, 2.0)]
        public decimal Turn_Back_Share { get => _settings.Close_Back_Share; set => Set(ref _settings.Close_Back_Share, value); }
        [Display(Name = "Candles that set what is normal", GroupName = "02. How strict", Order = 10), Range(10, 300)]
        public int Normal_Bars { get => _settings.Normal_Bars; set => Set(ref _settings.Normal_Bars, Math.Max(10, value)); }
        [Display(Name = "Follow each one for (candles)", GroupName = "02. How strict", Order = 11), Range(5, 500)]
        public int Track_Bars { get => _settings.Track_Bars; set => Set(ref _settings.Track_Bars, Math.Max(1, value)); }
        [Display(Name = "Days of big trades to load", GroupName = "02. How strict", Order = 12), Range(1, 10)]
        public int Big_Trade_Days { get; set; } = 3;

        [Display(Name = "Show the hold line", GroupName = "03. Display", Order = 1)]
        public bool Show_Lines { get; set; } = true;
        [Display(Name = "Show ones that broke (faded)", GroupName = "03. Display", Order = 2)]
        public bool Show_Broken { get; set; } = true;
        [Display(Name = "Label the latest (count)", GroupName = "03. Display", Order = 3), Range(0, 100)]
        public int Label_Count { get; set; } = 8;
        [Display(Name = "Keep the text on ones that broke", GroupName = "03. Display", Order = 3)]
        public bool Text_On_Broken { get; set; } = true;
        [Display(Name = "Show status box", GroupName = "03. Display", Order = 4)]
        public bool Show_Status { get; set; } = true;
        [Display(Name = "Status corner", GroupName = "03. Display", Order = 5)]
        public FootprintStatusCorner Status_Corner { get; set; } = FootprintStatusCorner.Bottom_Left;
        [Display(Name = "Status offset X (px, set by dragging)", GroupName = "03. Display", Order = 6)]
        public int Status_Offset_X { get; set; }
        [Display(Name = "Status offset Y (px, set by dragging)", GroupName = "03. Display", Order = 7)]
        public int Status_Offset_Y { get; set; }
        [Display(Name = "Font size", GroupName = "03. Display", Order = 8), Range(7, 24)]
        public int Font_Size { get; set; } = 10;
        [Display(Name = "Absorption color", GroupName = "03. Display", Order = 9)]
        public Color Absorption_Color { get; set; } = Color.FromArgb(242, 200, 75);
        [Display(Name = "Exhaustion color", GroupName = "03. Display", Order = 10)]
        public Color Exhaustion_Color { get; set; } = Color.FromArgb(143, 193, 245);
        [Display(Name = "UTC offset if time zone lookup fails", GroupName = "03. Display", Order = 11), Range(-12, 14)]
        public int Fallback_Utc_Offset_Hours { get; set; } = -5;

        [Display(Name = "Alert when one is marked (closed candle)", GroupName = "04. Alerts", Order = 1)]
        public bool Alert_On_Read { get; set; }
        [Display(Name = "Alert sound file", GroupName = "04. Alerts", Order = 2)]
        public string Alert_Sound_File { get; set; } = "alert1";

        #endregion

        #region State

        private readonly object _engine_lock = new object();
        private Footprint_Engine _engine = new Footprint_Engine();
        private List<Footprint_Read> _forming_reads = new List<Footprint_Read>();
        private int _last_closed_bar_read = -1, _forming_bar = -1;
        private long _last_forming_look;
        private TimeZoneInfo _eastern_zone;
        private bool _eastern_zone_checked;

        private Point _mouse = new Point(-1, -1);
        private bool _hover_shown, _dragging_status;
        private volatile List<Rectangle> _drawn_boxes = new List<Rectangle>();
        private Rectangle _status_rectangle = Rectangle.Empty;
        private Point _drag_start_mouse, _drag_start_offset;

        private static readonly Color Panel_Background = Color.FromArgb(225, 18, 20, 26);
        private static readonly Color Panel_Text = Color.FromArgb(222, 224, 230);
        private static readonly Color Muted_Color = Color.FromArgb(150, 152, 160);

        #endregion

        public FootprintTracker() : base(true)
        {
            DenyToChangePanel = true;
            EnableCustomDrawing = true;
            SubscribeToDrawingEvents(DrawingLayouts.Final);
            DataSeries[0].IsHidden = true;
            ((ValueDataSeries)DataSeries[0]).VisualType = VisualMode.Hide;
        }

        #region Reading the candles

        protected override void OnCalculate(int bar, decimal value)
        {
            lock (_engine_lock)
            {
                if (bar == 0) { _engine = New_Engine(); _last_closed_bar_read = -1; _forming_reads = new List<Footprint_Read>(); _last_forming_look = 0; }
                while (_last_closed_bar_read < bar - 1)                 // closed candles, each one once
                {
                    _last_closed_bar_read++;
                    var found = _engine.Add_Closed_Bar(To_Footprint_Bar(_last_closed_bar_read));
                    _forming_reads = new List<Footprint_Read>();
                    if (Alert_On_Read && _last_closed_bar_read >= CurrentBar - 2) foreach (var read in found) Send_Alert(read);
                }

                if (bar >= CurrentBar - 1 && CurrentBar > 2) Request_Big_Trades(GetCandle(bar).Time);

                // the candle still forming: a few looks a second is plenty
                if (!Show_Forming) { _forming_reads = new List<Footprint_Read>(); return; }
                if (bar < CurrentBar - 1 || (bar == _forming_bar && Environment.TickCount64 - _last_forming_look < 250)) return;
                _forming_bar = bar;
                _last_forming_look = Environment.TickCount64;
                _forming_reads = _engine.Look_At_Forming_Bar(To_Footprint_Bar(bar));
            }
        }

        private Footprint_Engine New_Engine()
        {
            var engine = new Footprint_Engine
            {
                Find_Absorption = Find_Absorption, Find_Exhaustion = Find_Exhaustion, Only_At_Levels = Only_At_Levels, Level_Tolerance_Points = Level_Tolerance_Points,
                Heavy_Top_Percent = Absorption_Top_Share, Heavy_Times_Normal = Heavy_Times_Normal, Exhaustion_Push = Exhaustion_Push, Exhaustion_Fade = Exhaustion_Left,
                Swing_Move = Swing_Move, Big_Print_Day = Big_Print_Day, Big_Print_Night = Big_Print_Night,
                Close_Back_Share = Turn_Back_Share, Swing_Bars = Turn_Candles, Normal_Bars = Normal_Bars, Track_Bars = Track_Bars,
                Tick_Size = InstrumentInfo?.TickSize > 0 ? InstrumentInfo.TickSize : 0.25m
            };
            return engine;
        }

        private Footprint_Bar To_Footprint_Bar(int bar)
        {
            var candle = GetCandle(bar);
            var footprint_bar = new Footprint_Bar { Bar = bar, Time_Et = To_Eastern(candle.Time), Open = candle.Open, High = candle.High, Low = candle.Low, Close = candle.Close, Volume = candle.Volume, Delta = candle.Delta };
            try
            {
                foreach (var level in candle.GetAllPriceLevels()) footprint_bar.Rows.Add(new Footprint_Row { Price = level.Price, Bid = level.Bid, Ask = level.Ask, Volume = level.Volume });
                footprint_bar.Rows.Sort((a, b) => a.Price.CompareTo(b.Price));
            }
            catch { footprint_bar.Rows.Clear(); }
            footprint_bar.Prints = Big_Trades_Between(candle.Time, bar + 1 < CurrentBar ? GetCandle(bar + 1).Time : DateTime.MaxValue);
            return footprint_bar;
        }

        // ---- big trades, kept in time order so every candle can look up its own
        private class Big_Trade { public DateTime Time; public CumulativeTrade Source; public Footprint_Print Print; }
        private const decimal Smallest_Trade_Kept = 20m;
        private readonly object _trades_lock = new object();
        private List<Big_Trade> _big_trades = new List<Big_Trade>();
        private bool _trades_requested, _recalculating_with_trades;

        protected override void OnRecalculate()
        {
            if (_recalculating_with_trades) { _recalculating_with_trades = false; return; }
            _trades_requested = false;                                  // history may have changed: ask for the trades again once it is read
        }

        private void Request_Big_Trades(DateTime last_candle_time)
        {
            if (_trades_requested) return;
            _trades_requested = true;
            try { RequestForCumulativeTrades(new CumulativeTradesRequest(last_candle_time.AddDays(-Big_Trade_Days))); } catch { }
        }

        private static Big_Trade To_Big_Trade(CumulativeTrade trade) => new Big_Trade
        {
            Time = trade.Time, Source = trade,
            Print = new Footprint_Print { Side = trade.Direction == TradeDirection.Buy ? 1 : -1, Price = trade.Lastprice, Volume = trade.Volume }
        };

        protected override void OnCumulativeTradesResponse(CumulativeTradesRequest request, IEnumerable<CumulativeTrade> cumulativeTrades)
        {
            try
            {
                var loaded = cumulativeTrades.Where(t => t.Direction != TradeDirection.Between && t.Volume >= Smallest_Trade_Kept).Select(To_Big_Trade).OrderBy(t => t.Time).ToList();
                lock (_trades_lock)
                {
                    DateTime loaded_until = loaded.Count > 0 ? loaded[loaded.Count - 1].Time : DateTime.MinValue;
                    loaded.AddRange(_big_trades.Where(t => t.Time > loaded_until));     // anything that traded live while this was loading
                    _big_trades = loaded;
                }
                _recalculating_with_trades = true;
                RecalculateValues();
            }
            catch { }
        }

        protected override void OnCumulativeTrade(CumulativeTrade trade) => Keep_Live_Trade(trade);
        protected override void OnUpdateCumulativeTrade(CumulativeTrade trade) => Keep_Live_Trade(trade);

        private void Keep_Live_Trade(CumulativeTrade trade)
        {
            if (trade.Direction == TradeDirection.Between || trade.Volume < Smallest_Trade_Kept) return;
            lock (_trades_lock)
            {
                for (int k = _big_trades.Count - 1; k >= 0 && k >= _big_trades.Count - 20; k--)
                    if (ReferenceEquals(_big_trades[k].Source, trade)) { _big_trades[k].Print = To_Big_Trade(trade).Print; return; }     // the same trade still filling
                int at = _big_trades.Count;
                while (at > 0 && _big_trades[at - 1].Time > trade.Time) at--;
                _big_trades.Insert(at, To_Big_Trade(trade));
            }
        }

        private List<Footprint_Print> Big_Trades_Between(DateTime from, DateTime until)
        {
            var prints = new List<Footprint_Print>();
            lock (_trades_lock)
            {
                int low = 0, high = _big_trades.Count;
                while (low < high) { int middle = (low + high) / 2; if (_big_trades[middle].Time < from) low = middle + 1; else high = middle; }
                for (int k = low; k < _big_trades.Count && _big_trades[k].Time < until; k++) prints.Add(_big_trades[k].Print);
            }
            return prints;
        }

        private DateTime To_Eastern(DateTime time_utc)
        {
            if (!_eastern_zone_checked)
            {
                _eastern_zone_checked = true;
                foreach (var zone_id in new[] { "America/New_York", "Eastern Standard Time" })
                    try { _eastern_zone = TimeZoneInfo.FindSystemTimeZoneById(zone_id); break; } catch { }
            }
            if (_eastern_zone != null)
                try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(time_utc, DateTimeKind.Utc), _eastern_zone); } catch { }
            return time_utc.AddHours(Fallback_Utc_Offset_Hours);
        }

        private void Send_Alert(Footprint_Read read)
        {
            try { AddAlert(Alert_Sound_File, $"{Title_Of(read)} at {Price_Text(read.Edge)}{(read.Level_Names.Count > 0 ? " · " + read.Level_Text : "")}"); } catch { }
        }

        #endregion

        #region Words

        private static string Price_Text(decimal price) => price.ToString("#,0.00", CultureInfo.InvariantCulture);
        private static string Time_Text(DateTime time) => time.ToString("h:mm tt", CultureInfo.InvariantCulture);
        private static string Points_Text(decimal points) => points.ToString("0.##", CultureInfo.InvariantCulture);
        private static string Title_Of(Footprint_Read read) => $"{read.Pushing_Side} {(read.Kind == Footprint_Read_Kind.Absorption ? "absorbed" : "exhausted")}";

        private DateTime Time_Of_Bar(int bar) => bar >= 0 && bar < _engine.Bars.Count ? _engine.Bars[bar].Time_Et : DateTime.MinValue;
        private int Candles_Since(Footprint_Read read) => Math.Max(0, _engine.Bars.Count - 1 - read.Bar);

        private string State_Text(Footprint_Read read) =>
            read.State == Footprint_Read_State.Broken ? $"broke {Time_Text(Time_Of_Bar(read.End_Bar))}"
            : read.State == Footprint_Read_State.Replaced ? "hit again right after"
            : read.State == Footprint_Read_State.Expired ? $"held {Track_Bars} candles"
            : Candles_Since(read) == 0 ? "just closed" : $"holding {Candles_Since(read)} candle{(Candles_Since(read) == 1 ? "" : "s")}";

        // why the mark is there, in plain words
        private List<string> Explain(Footprint_Read read, bool is_forming)
        {
            bool at_high = read.Side > 0;
            string sold = at_high ? "bought" : "sold", edge_name = at_high ? "high" : "low";
            var lines = new List<string> { $"{Title_Of(read)}{(is_forming ? "?" : "")} · {Time_Text(read.Time_Et)}" };
            string zone_text = $"{sold} in the last {Points_Text(Math.Round(read.Zone_Points * 4) / 4)} pts into the {edge_name}";
            if (read.Kind == Footprint_Read_Kind.Absorption)
            {
                lines.Add($"{read.Contracts:#,0} {zone_text}, {read.Times_Normal:0.0}x normal");
                lines.Add($"Most of it at {Price_Text(read.Block_Low)} to {Price_Text(read.Block_High)}");
            }
            else
            {
                lines.Add($"Only {read.Contracts:#,0} {zone_text}");
                lines.Add($"Earlier in this {Points_Text(read.Move_Points)}-pt move the strongest push was {read.Contracts_Before:#,0}");
            }
            if (read.Big_Print > 0) lines.Add($"One trade of {read.Big_Print:#,0} at {Price_Text(read.Big_Print_Price)}");
            if (is_forming) lines.Add($"Building: needs the next candle to hold {Price_Text(read.Edge)}");
            else lines.Add($"Then price stopped: no new {edge_name}, closed {Points_Text(read.Points_Back)} pts back {(at_high ? "down" : "up")}");
            if (read.Level_Names.Count > 0) lines.Add("At " + string.Join(" + ", read.Level_Names.Take(3)) + (read.Level_Names.Count > 3 ? $" +{read.Level_Names.Count - 3}" : ""));
            if (is_forming) return lines;
            string state = State_Text(read);
            string tested = read.Tests > 0 ? $", retested {read.Tests}x" : "";
            lines.Add(char.ToUpperInvariant(state[0]) + state.Substring(1) + tested + (read.Best_Move > 0 ? $", moved up to {Points_Text(read.Best_Move)} pts away" : ""));
            return lines;
        }

        #endregion

        #region Drawing

        private Color Color_Of(Footprint_Read read) => read.Kind == Footprint_Read_Kind.Absorption ? Absorption_Color : Exhaustion_Color;
        private static Color With_Alpha(Color color, int alpha) => Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), color.R, color.G, color.B);

        private static void Draw_Text(RenderContext context, string text, RenderFont font, Color color, int x, int y)
        {
            var size = context.MeasureString(text, font);
            context.DrawString(text, font, color, new Rectangle(x, y, size.Width + 2, size.Height));
        }

        private static void Draw_Dashed_Box(RenderContext context, RenderPen pen, Rectangle box)
        {
            const int dash = 5, gap = 4;
            for (int x = box.Left; x < box.Right; x += dash + gap)
            {
                int end = Math.Min(box.Right, x + dash);
                context.DrawLine(pen, x, box.Top, end, box.Top);
                context.DrawLine(pen, x, box.Bottom, end, box.Bottom);
            }
            for (int y = box.Top; y < box.Bottom; y += dash + gap)
            {
                int end = Math.Min(box.Bottom, y + dash);
                context.DrawLine(pen, box.Left, y, box.Left, end);
                context.DrawLine(pen, box.Right, y, box.Right, end);
            }
        }

        // exactly the rows of the block, exactly as wide as the candle's footprint (at least 4 px, so it can be seen zoomed out)
        private Rectangle Box_Of(Footprint_Read read)
        {
            int half_width = Math.Max(3, (int)(ChartInfo.PriceChartContainer.BarsWidth / 2m));
            int left = ChartInfo.GetXByBar(read.Bar, false) - half_width, right = ChartInfo.GetXByBar(read.Bar, false) + half_width;
            decimal tick = _engine.Tick_Size, rows = (read.Block_High - read.Block_Low) / tick;
            int y_high = ChartInfo.GetYByPrice(read.Block_High, false), y_low = ChartInfo.GetYByPrice(read.Block_Low, false);
            int half_row = rows > 0 ? (int)Math.Round((y_low - y_high) / rows / 2m) : 1;
            int top = y_high - half_row, height = Math.Max(4, y_low + half_row - top);
            return new Rectangle(left - 1, top - 1, right - left + 2, height + 2);
        }

        protected override void OnRender(RenderContext context, DrawingLayouts layout)
        {
            if (ChartInfo == null || Container == null) return;
            var region = Container.Region;
            lock (_engine_lock)
            {
                if (_engine.Bars.Count == 0) return;
                var font = new RenderFont("Arial", Font_Size);
                var boxes = new List<Rectangle>();
                Footprint_Read hovered = null;
                bool hovered_forming = false;
                int labels = 0;

                foreach (var read in _forming_reads)
                    if (read.Bar == _engine.Bars.Count || read.Confirmed_Bar < 0) Draw_One(read, true);
                for (int k = _engine.Reads.Count - 1; k >= 0; k--)
                {
                    var read = _engine.Reads[k];
                    if (read.Bar < FirstVisibleBarNumber - Track_Bars) break;
                    if (read.Bar > LastVisibleBarNumber || (read.State == Footprint_Read_State.Broken && !Show_Broken)) continue;
                    Draw_One(read, false);
                }

                void Draw_One(Footprint_Read read, bool is_forming)
                {
                    var box = Box_Of(read);
                    if (Show_Lines && !is_forming) Draw_Hold_Line(context, region, read, box);
                    if (read.Bar < FirstVisibleBarNumber || box.Bottom < region.Top || box.Top > region.Bottom) return;
                    Draw_Box(context, read, box, is_forming);
                    boxes.Add(box);
                    if (hovered == null && Is_Under_Mouse(box)) { hovered = read; hovered_forming = is_forming; }
                    if (read.State != Footprint_Read_State.Replaced && (Text_On_Broken || read.State != Footprint_Read_State.Broken) && labels++ < Label_Count) Draw_Label(context, region, read, box, font, is_forming);
                }

                _drawn_boxes = boxes;
                if (Show_Status) Draw_Status(context, region, font);
                _hover_shown = hovered != null;
                if (hovered != null) Draw_Hover_Box(context, region, font, hovered, hovered_forming);
            }
        }

        private void Draw_Box(RenderContext context, Footprint_Read read, Rectangle box, bool is_forming)
        {
            bool faded = read.State == Footprint_Read_State.Broken || read.State == Footprint_Read_State.Replaced;
            var color = With_Alpha(Color_Of(read), faded ? 110 : 255);
            // outline only, so the numbers in the cells stay readable
            if (is_forming) { Draw_Dashed_Box(context, new RenderPen(color, 1), box); return; }
            context.DrawRectangle(new RenderPen(color, faded ? 1 : 2), box);
        }

        // the price that has to hold: runs until a candle closes past it
        private void Draw_Hold_Line(RenderContext context, Rectangle region, Footprint_Read read, Rectangle box)
        {
            if (read.State == Footprint_Read_State.Replaced) return;
            bool holding = read.State == Footprint_Read_State.Holding;
            int y = read.Side > 0 ? Math.Min(box.Top, ChartInfo.GetYByPrice(read.Edge, false)) : Math.Max(box.Bottom, ChartInfo.GetYByPrice(read.Edge, false));
            int from = Math.Max(region.Left, box.Right), to = holding ? region.Right : Math.Min(region.Right, ChartInfo.GetXByBar(read.End_Bar, false));
            if (to <= from || y < region.Top || y > region.Bottom) return;
            var color = With_Alpha(Color_Of(read), holding ? 200 : 80);
            context.DrawLine(new RenderPen(color, 1), from, y, to, y);
            if (read.State != Footprint_Read_State.Broken || to >= region.Right) return;
            var cross = new RenderPen(With_Alpha(Color_Of(read), 190), 2);              // a small x where it broke
            context.DrawLine(cross, to - 3, y - 3, to + 3, y + 3);
            context.DrawLine(cross, to - 3, y + 3, to + 3, y - 3);
        }

        private void Draw_Label(RenderContext context, Rectangle region, Footprint_Read read, Rectangle box, RenderFont font, bool is_forming)
        {
            bool absorption = read.Kind == Footprint_Read_Kind.Absorption, broken = read.State == Footprint_Read_State.Broken;
            string text = (absorption ? $"{(is_forming ? "Absorbing" : "Absorbed")} {read.Contracts:#,0}" : is_forming ? "Running out" : "Exhausted");
            var lines = new List<string> { text };
            if (broken) lines.Add($"held {read.End_Bar - read.Confirmed_Bar}, broke");       // candles from when it turned solid
            else if (read.Level_Names.Count > 0) lines.Add(read.Level_Text);
            int line_height = context.MeasureString("Ag", font).Height, center = (box.Left + box.Right) / 2;
            int edge_y = ChartInfo.GetYByPrice(read.Edge, false);
            int y = read.Side > 0 ? Math.Min(box.Top, edge_y) - 6 - lines.Count * line_height : Math.Max(box.Bottom, edge_y) + 6;
            y = Math.Max(region.Top, Math.Min(y, region.Bottom - lines.Count * line_height));
            foreach (string line in lines)
            {
                int width = context.MeasureString(line, font).Width;
                int x = Math.Max(region.Left + 2, Math.Min(center - width / 2, region.Right - width - 4));
                context.FillRectangle(With_Alpha(Panel_Background, 170), new Rectangle(x - 3, y, width + 6, line_height));
                Draw_Text(context, line, font, With_Alpha(Color_Of(read), broken ? 140 : 255), x, y);
                y += line_height;
            }
        }

        // two lines, highs and lows: the latest one still holding, or if none is, the latest one and when it broke
        private void Draw_Status(RenderContext context, Rectangle region, RenderFont font)
        {
            var today = _engine.Bars[_engine.Bars.Count - 1].Time_Et.AddHours(6).Date;
            var lines = new List<(string text, Color color)>();
            foreach (int side in new[] { 1, -1 })
            {
                var read = _engine.Reads.LastOrDefault(r => r.Side == side && r.State == Footprint_Read_State.Holding && r.Time_Et.AddHours(6).Date == today) ?? _engine.Reads.LastOrDefault(r => r.Side == side);
                string where = side > 0 ? "High" : "Low";
                if (read == null || read.Time_Et.AddHours(6).Date != today) lines.Add(($"{where}: nothing yet today", Muted_Color));
                else lines.Add(($"{where}: {Title_Of(read).ToLowerInvariant()} {Price_Text(read.Edge)} · {Time_Text(read.Time_Et)} · {State_Text(read)}", read.State == Footprint_Read_State.Holding ? Color_Of(read) : Muted_Color));
            }
            if (!_engine.Bars.Skip(Math.Max(0, _engine.Bars.Count - 20)).Any(b => b.Rows.Count > 0)) lines = new List<(string, Color)> { ("Footprint Tracker: no footprint data on this chart", Muted_Color) };

            int line_height = context.MeasureString("Ag", font).Height + 2;
            int width = lines.Max(l => context.MeasureString(l.text, font).Width) + 16, height = lines.Count * line_height + 8;
            bool on_left = Status_Corner == FootprintStatusCorner.Top_Left || Status_Corner == FootprintStatusCorner.Bottom_Left;
            bool on_top = Status_Corner == FootprintStatusCorner.Top_Left || Status_Corner == FootprintStatusCorner.Top_Right;
            int wanted_x = (on_left ? region.Left + 10 : region.Right - width - 70) + Status_Offset_X, wanted_y = (on_top ? region.Top + 30 : region.Bottom - height - 16) + Status_Offset_Y;
            int x = Math.Max(region.Left, Math.Min(wanted_x, region.Right - width)), y = Math.Max(region.Top, Math.Min(wanted_y, region.Bottom - height));
            if (_dragging_status) { Status_Offset_X += x - wanted_x; Status_Offset_Y += y - wanted_y; }      // no hidden offset past the chart edge
            _status_rectangle = new Rectangle(x, y, width, height);
            context.FillRectangle(Panel_Background, _status_rectangle);
            for (int k = 0; k < lines.Count; k++) Draw_Text(context, lines[k].text, font, lines[k].color, x + 7, y + 4 + k * line_height);
        }

        private void Draw_Hover_Box(RenderContext context, Rectangle region, RenderFont font, Footprint_Read read, bool is_forming)
        {
            var lines = Explain(read, is_forming);
            int line_height = context.MeasureString("Ag", font).Height + 3;
            int width = lines.Max(l => context.MeasureString(l, font).Width) + 18, height = lines.Count * line_height + 12;
            int x = _mouse.X + 16 + width <= region.Right ? _mouse.X + 16 : _mouse.X - 16 - width, y = _mouse.Y + 16;
            x = Math.Max(region.Left, Math.Min(x, region.Right - width));
            y = Math.Max(region.Top, Math.Min(y, region.Bottom - height));
            var area = new Rectangle(x, y, width, height);
            context.FillRectangle(With_Alpha(Panel_Background, 245), area);
            context.DrawRectangle(new RenderPen(With_Alpha(Color_Of(read), 160), 1), area);
            for (int k = 0; k < lines.Count; k++) Draw_Text(context, lines[k], font, k == 0 ? Color_Of(read) : Panel_Text, x + 8, y + 6 + k * line_height);
        }

        #endregion

        #region Mouse

        private bool Is_Under_Mouse(Rectangle box) => _mouse.X >= box.Left - 2 && _mouse.X <= box.Right + 2 && _mouse.Y >= box.Top - 3 && _mouse.Y <= box.Bottom + 3;

        public override bool ProcessMouseDown(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            if (!Show_Status || e.Button != OFT.Rendering.Control.RenderControlMouseButtons.Left || !_status_rectangle.Contains(e.X, e.Y)) return base.ProcessMouseDown(e);
            _dragging_status = true;
            _drag_start_mouse = new Point(e.X, e.Y);
            _drag_start_offset = new Point(Status_Offset_X, Status_Offset_Y);
            return true;
        }

        public override bool ProcessMouseMove(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            _mouse = new Point(e.X, e.Y);
            if (_dragging_status)
            {
                Status_Offset_X = _drag_start_offset.X + (e.X - _drag_start_mouse.X);
                Status_Offset_Y = _drag_start_offset.Y + (e.Y - _drag_start_mouse.Y);
                RedrawChart();
                return true;
            }
            if (_hover_shown || _drawn_boxes.Any(Is_Under_Mouse)) RedrawChart();
            return base.ProcessMouseMove(e);
        }

        public override bool ProcessMouseUp(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            if (!_dragging_status) return base.ProcessMouseUp(e);
            _dragging_status = false;
            return true;
        }

        #endregion
    }
}
