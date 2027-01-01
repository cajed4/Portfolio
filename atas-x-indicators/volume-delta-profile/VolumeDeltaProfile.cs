// Volume + Delta Profile — back-to-back session profile for ATAS X
// One profile per session (RTH + ETH split, Globex day, RTH only, or week). Delta grows to the LEFT of the
// center line, total volume grows to the RIGHT, both on the same price rows — the same idea
// as Deep Charts' "Delta and Total Volume" profile mode. Display only, no orders.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using System.Linq;
using ATAS.Indicators;
using OFT.Rendering.Context;
using OFT.Rendering.Tools;

namespace CustomIndicators
{
    public enum ProfilePeriod { Rth_And_Eth_Split, Globex_Day, Rth_Only, Week, Every_5_Minutes, Every_15_Minutes, Every_30_Minutes, Every_Hour, Every_4_Hours, Custom_Minutes }
    public enum DeltaScaleMode { Own_Largest_Delta, Same_Scale_As_Volume }
    public enum ProfilePlacement { Delta_Behind_Session_Start, Inside_Session }
    public enum ExternalProfileRange { Visible_Range, Current_Globex_Day, Current_Rth_Session }
    public enum ExternalProfileSide { Left, Right }

    [DisplayName("Volume + Delta Profile")]
    public class VolumeDeltaProfile : Indicator
    {
        // =====================================================================
        #region Settings

        private ProfilePeriod _profile_period = ProfilePeriod.Every_Hour;
        private int _ticks_per_row = 4;
        private int _fallback_utc_offset_hours = -5;
        private int _value_area_percent = 70;

        // ---- 01. Session
        [Display(Name = "Profile period", GroupName = "01. Session", Order = 1)]
        public ProfilePeriod Profile_Period { get => _profile_period; set { _profile_period = value; RecalculateValues(); } }
        [Display(Name = "Custom period length (minutes)", GroupName = "01. Session", Order = 2), Range(1, 1440)]
        public int Custom_Period_Minutes { get => _custom_period_minutes; set { _custom_period_minutes = Math.Max(1, value); RecalculateValues(); } }
        private int _custom_period_minutes = 60;
        [Display(Name = "Profiles to show (0 = all on the chart)", GroupName = "01. Session", Order = 3), Range(0, 5000)]
        public int Profiles_To_Show { get; set; } = 0;
        [Display(Name = "UTC offset if time zone lookup fails", GroupName = "01. Session", Order = 3), Range(-12, 14)]
        public int Fallback_Utc_Offset_Hours { get => _fallback_utc_offset_hours; set { _fallback_utc_offset_hours = value; RecalculateValues(); } }

        // ---- 02. Profile
        [Display(Name = "Ticks per row", GroupName = "02. Profile", Order = 1), Range(1, 200)]
        public int Ticks_Per_Row { get => _ticks_per_row; set { _ticks_per_row = Math.Max(1, value); RecalculateValues(); } }
        [Display(Name = "Value area %", GroupName = "02. Profile", Order = 2), Range(50, 95)]
        public int Value_Area_Percent { get => _value_area_percent; set { _value_area_percent = value; RecalculateValues(); } }
        [Display(Name = "Profile width (% of session width)", GroupName = "02. Profile", Order = 3), Range(10, 100)]
        public int Profile_Width_Percent { get; set; } = 70;
        [Display(Name = "Delta side share of the width (%)", GroupName = "02. Profile", Order = 4), Range(10, 90)]
        public int Delta_Side_Percent { get; set; } = 40;
        [Display(Name = "Developing profile minimum width (px)", GroupName = "02. Profile", Order = 5), Range(40, 1000)]
        public int Developing_Minimum_Width_Pixels { get; set; } = 220;
        [Display(Name = "Delta scale", GroupName = "02. Profile", Order = 6)]
        public DeltaScaleMode Delta_Scale { get; set; } = DeltaScaleMode.Own_Largest_Delta;

        // ---- 03. Levels
        [Display(Name = "Show POC", GroupName = "03. Levels", Order = 1)]
        public bool Show_Poc { get; set; } = true;
        [Display(Name = "Show VAH / VAL", GroupName = "03. Levels", Order = 2)]
        public bool Show_Value_Area_Lines { get; set; } = true;
        [Display(Name = "Outline the biggest delta row", GroupName = "03. Levels", Order = 3)]
        public bool Show_Max_Delta_Row { get; set; } = true;
        [Display(Name = "Extend previous profile's levels to the right", GroupName = "03. Levels", Order = 4)]
        public bool Extend_Prior_Session_Levels { get; set; } = true;
        [Display(Name = "   previous POC", GroupName = "03. Levels", Order = 6)]
        public bool Extend_Previous_Poc { get; set; } = true;
        [Display(Name = "   previous VAH", GroupName = "03. Levels", Order = 7)]
        public bool Extend_Previous_Vah { get; set; } = true;
        [Display(Name = "   previous VAL", GroupName = "03. Levels", Order = 8)]
        public bool Extend_Previous_Val { get; set; } = true;
        [Display(Name = "Split mode: extend overnight high / low during RTH", GroupName = "03. Levels", Order = 5)]
        public bool Extend_Overnight_High_Low { get; set; } = true;

        // ---- 04. Text
        [Display(Name = "Show row numbers (when rows are tall enough)", GroupName = "04. Text", Order = 1)]
        public bool Show_Row_Numbers { get; set; } = true;
        [Display(Name = "Show session totals", GroupName = "04. Text", Order = 2)]
        public bool Show_Session_Totals { get; set; } = true;
        [Display(Name = "Font size", GroupName = "04. Text", Order = 3), Range(6, 16)]
        public int Font_Size { get; set; } = 8;
        [Display(Name = "Label each profile (RTH / ETH + date)", GroupName = "04. Text", Order = 5)]
        public bool Show_Segment_Labels { get; set; } = true;
        [Display(Name = "Show current mode in the corner", GroupName = "04. Text", Order = 6)]
        public bool Show_Mode_Label { get; set; } = true;
        [Display(Name = "Text color", GroupName = "04. Text", Order = 4)]
        public Color Text_Color { get; set; } = Color.FromArgb(220, 222, 228);

        // ---- 05. Opacity (0 = invisible, 100 = solid)
        [Display(Name = "Volume bars inside value area (%)", GroupName = "05. Opacity", Order = 1), Range(0, 100)]
        public int Volume_Inside_Value_Opacity_Percent { get; set; } = 70;
        [Display(Name = "Volume bars outside value area (%)", GroupName = "05. Opacity", Order = 2), Range(0, 100)]
        public int Volume_Outside_Value_Opacity_Percent { get; set; } = 45;
        [Display(Name = "POC row (%)", GroupName = "05. Opacity", Order = 3), Range(0, 100)]
        public int Poc_Row_Opacity_Percent { get; set; } = 90;
        [Display(Name = "Delta bars (%)", GroupName = "05. Opacity", Order = 4), Range(0, 100)]
        public int Delta_Opacity_Percent { get; set; } = 70;
        [Display(Name = "Biggest delta row (%)", GroupName = "05. Opacity", Order = 5), Range(0, 100)]
        public int Max_Delta_Row_Opacity_Percent { get; set; } = 100;
        [Display(Name = "POC / VAH / VAL lines (%)", GroupName = "05. Opacity", Order = 6), Range(0, 100)]
        public int Level_Line_Opacity_Percent { get; set; } = 90;
        [Display(Name = "Extended prior / overnight lines (%)", GroupName = "05. Opacity", Order = 7), Range(0, 100)]
        public int Extended_Line_Opacity_Percent { get; set; } = 65;
        [Display(Name = "Center line (%)", GroupName = "05. Opacity", Order = 8), Range(0, 100)]
        public int Axis_Opacity_Percent { get; set; } = 60;

        // ---- 06. Colors (opacity comes from section 05)
        [Display(Name = "Volume inside value area", GroupName = "06. Colors", Order = 1)]
        public Color Volume_Inside_Value_Color { get; set; } = Color.FromArgb(80, 135, 210);
        [Display(Name = "Volume outside value area", GroupName = "06. Colors", Order = 2)]
        public Color Volume_Outside_Value_Color { get; set; } = Color.FromArgb(120, 128, 145);
        [Display(Name = "POC (row and line)", GroupName = "06. Colors", Order = 3)]
        public Color Poc_Color { get; set; } = Color.FromArgb(240, 170, 40);
        [Display(Name = "Positive delta (buyers)", GroupName = "06. Colors", Order = 4)]
        public Color Positive_Delta_Color { get; set; } = Color.FromArgb(0, 190, 120);
        [Display(Name = "Negative delta (sellers)", GroupName = "06. Colors", Order = 5)]
        public Color Negative_Delta_Color { get; set; } = Color.FromArgb(230, 70, 70);
        [Display(Name = "VAH / VAL lines", GroupName = "06. Colors", Order = 6)]
        public Color Value_Line_Color { get; set; } = Color.FromArgb(110, 165, 235);
        [Display(Name = "Overnight high / low lines", GroupName = "06. Colors", Order = 7)]
        public Color Overnight_Range_Color { get; set; } = Color.FromArgb(190, 150, 220);
        [Display(Name = "Center line", GroupName = "06. Colors", Order = 8)]
        public Color Axis_Color { get; set; } = Color.FromArgb(200, 200, 210);
        [Display(Name = "Biggest delta row outline", GroupName = "06. Colors", Order = 9)]
        public Color Max_Delta_Outline_Color { get; set; } = Color.White;
        [Display(Name = "Split mode: color ETH profiles differently", GroupName = "06. Colors", Order = 10)]
        public bool Use_Eth_Colors { get; set; } = true;
        [Display(Name = "ETH volume inside value area", GroupName = "06. Colors", Order = 11)]
        public Color Eth_Volume_Inside_Value_Color { get; set; } = Color.FromArgb(150, 105, 215);
        [Display(Name = "ETH volume outside value area", GroupName = "06. Colors", Order = 12)]
        public Color Eth_Volume_Outside_Value_Color { get; set; } = Color.FromArgb(115, 100, 140);
        [Display(Name = "Segment label (RTH / ETH)", GroupName = "06. Colors", Order = 13)]
        public Color Segment_Label_Color { get; set; } = Color.FromArgb(235, 235, 240);

        // ---- 07. Layout
        [Display(Name = "Placement", GroupName = "07. Layout", Order = 0)]
        public ProfilePlacement Profile_Placement { get; set; } = ProfilePlacement.Delta_Behind_Session_Start;
        [Display(Name = "Live profile at the chart's right edge", GroupName = "07. Layout", Order = 4)]
        public bool Live_Profile_At_Right_Edge { get; set; } = false;
        [Display(Name = "Right edge margin (px)", GroupName = "07. Layout", Order = 5), Range(0, 400)]
        public int Right_Edge_Margin_Pixels { get; set; } = 60;
        // ---- 08. External profile (pinned to the side of the chart window)
        [Display(Name = "Show external profile", GroupName = "08. External profile", Order = 1)]
        public bool Show_External_Profile { get; set; } = false;
        [Display(Name = "Range", GroupName = "08. External profile", Order = 2)]
        public ExternalProfileRange External_Range { get; set; } = ExternalProfileRange.Visible_Range;
        [Display(Name = "Side", GroupName = "08. External profile", Order = 3)]
        public ExternalProfileSide External_Side { get; set; } = ExternalProfileSide.Left;
        [Display(Name = "Width (px)", GroupName = "08. External profile", Order = 4), Range(60, 1000)]
        public int External_Width_Pixels { get; set; } = 220;
        [Display(Name = "Distance from chart edge (px)", GroupName = "08. External profile", Order = 5), Range(0, 400)]
        public int External_Edge_Margin_Pixels { get; set; } = 6;
        [Display(Name = "Background opacity (%)", GroupName = "08. External profile", Order = 6), Range(0, 100)]
        public int External_Background_Opacity_Percent { get; set; } = 35;

        [Display(Name = "Shaded box behind each profile's time block", GroupName = "07. Layout", Order = 6)]
        public bool Show_Block_Background { get; set; } = true;
        [Display(Name = "Box opacity (%)", GroupName = "07. Layout", Order = 7), Range(0, 100)]
        public int Block_Background_Opacity_Percent { get; set; } = 35;
        [Display(Name = "Box color", GroupName = "07. Layout", Order = 8)]
        public Color Block_Background_Color { get; set; } = Color.FromArgb(40, 43, 50);

        [Display(Name = "Gap between rows", GroupName = "07. Layout", Order = 1)]
        public bool Show_Row_Gap { get; set; } = true;
        [Display(Name = "POC line width", GroupName = "07. Layout", Order = 2), Range(1, 5)]
        public int Poc_Line_Width { get; set; } = 2;
        [Display(Name = "VAH / VAL line width", GroupName = "07. Layout", Order = 3), Range(1, 5)]
        public int Value_Line_Width { get; set; } = 1;

        #endregion

        // =====================================================================
        #region Types and state

        private class ProfileRow
        {
            public decimal Volume;
            public decimal Ask_Volume;   // market buys
            public decimal Bid_Volume;   // market sells
            public decimal Delta => Ask_Volume - Bid_Volume;
        }

        private class SessionProfile
        {
            public DateTime Session_Key;
            public string Segment_Name = "";   // "ETH" / "RTH" in split mode
            public decimal Session_High, Session_Low;
            public bool Has_Range;
            public int Start_Bar;
            public int End_Bar;
            public Dictionary<decimal, ProfileRow> Rows_By_Price = new Dictionary<decimal, ProfileRow>();
            public bool Has_Levels;
            public decimal Total_Volume, Total_Delta, Max_Row_Volume, Max_Row_Abs_Delta;
            public decimal Poc_Price, Vah_Price, Val_Price, Max_Delta_Row_Price;
            public decimal Highest_Row_Price, Lowest_Row_Price;
        }

        private const int Max_Sessions_Kept = 5000;
        private readonly object _profile_lock = new object();
        private readonly List<SessionProfile> _sessions = new List<SessionProfile>();
        private SessionProfile _session_being_built;     // closed bars only
        private SessionProfile _developing_snapshot;     // closed bars + the forming bar, rebuilt each update
        private int _last_processed_bar = -1;
        private TimeZoneInfo _eastern_zone;
        private bool _eastern_zone_checked;

        #endregion

        public VolumeDeltaProfile() : base(true)
        {
            DenyToChangePanel = true;
            EnableCustomDrawing = true;
            SubscribeToDrawingEvents(DrawingLayouts.Final);
            DrawAbovePrice = false;   // profile sits behind the candles
            DataSeries[0].IsHidden = true;
        }

        protected override void OnRecalculate()
        {
            lock (_profile_lock)
            {
                _sessions.Clear();
                _session_being_built = null;
                _developing_snapshot = null;
                _last_processed_bar = -1;
            }
        }

        protected override void OnCalculate(int bar, decimal value)
        {
            lock (_profile_lock)
            {
                int last_closed_bar = bar - 1;
                while (_last_processed_bar < last_closed_bar)
                {
                    _last_processed_bar++;
                    Add_Closed_Bar(_last_processed_bar);
                }
                if (bar == CurrentBar - 1) Build_Developing_Snapshot(bar);
            }
        }

        // =====================================================================
        #region Building the profiles

        private decimal Tick_Size() => InstrumentInfo?.TickSize > 0 ? InstrumentInfo.TickSize : 0.25m;
        private decimal Row_Size() => Tick_Size() * Ticks_Per_Row;
        private static decimal Row_Price_For(decimal price, decimal row_size) => Math.Floor(price / row_size) * row_size;

        private void Add_Closed_Bar(int bar_index)
        {
            var candle = GetCandle(bar_index);
            DateTime? session_key = Session_Key_For(candle.Time);
            if (session_key == null) return;   // e.g. overnight bars in RTH-only mode

            if (_session_being_built == null || _session_being_built.Session_Key != session_key.Value)
            {
                if (_session_being_built != null) Compute_Levels(_session_being_built);
                _session_being_built = new SessionProfile { Session_Key = session_key.Value, Segment_Name = Segment_Name_For(session_key.Value), Start_Bar = bar_index, End_Bar = bar_index };
                _sessions.Add(_session_being_built);
                while (_sessions.Count > Max_Sessions_Kept) _sessions.RemoveAt(0);
            }
            _session_being_built.End_Bar = bar_index;
            Add_Candle_To_Rows(candle, _session_being_built);
            _session_being_built.Has_Levels = false;
        }

        private void Build_Developing_Snapshot(int forming_bar)
        {
            _developing_snapshot = null;
            if (_session_being_built != null && !_session_being_built.Has_Levels) Compute_Levels(_session_being_built);

            var candle = GetCandle(forming_bar);
            DateTime? session_key = Session_Key_For(candle.Time);
            if (session_key == null) return;

            var snapshot = new SessionProfile { Session_Key = session_key.Value, Segment_Name = Segment_Name_For(session_key.Value), Start_Bar = forming_bar, End_Bar = forming_bar };
            if (_session_being_built != null && _session_being_built.Session_Key == session_key.Value)
            {
                snapshot.Start_Bar = _session_being_built.Start_Bar;
                snapshot.Session_High = _session_being_built.Session_High;
                snapshot.Session_Low = _session_being_built.Session_Low;
                snapshot.Has_Range = _session_being_built.Has_Range;
                foreach (var pair in _session_being_built.Rows_By_Price)
                    snapshot.Rows_By_Price[pair.Key] = new ProfileRow { Volume = pair.Value.Volume, Ask_Volume = pair.Value.Ask_Volume, Bid_Volume = pair.Value.Bid_Volume };
            }
            Add_Candle_To_Rows(candle, snapshot);
            Compute_Levels(snapshot);
            _developing_snapshot = snapshot;
        }

        private void Add_Candle_To_Rows(IndicatorCandle candle, SessionProfile session)
        {
            if (!session.Has_Range) { session.Session_High = candle.High; session.Session_Low = candle.Low; session.Has_Range = true; }
            else { session.Session_High = Math.Max(session.Session_High, candle.High); session.Session_Low = Math.Min(session.Session_Low, candle.Low); }

            var rows_by_price = session.Rows_By_Price;
            decimal row_size = Row_Size();
            bool added_any_level = false;
            try
            {
                foreach (var price_level in candle.GetAllPriceLevels())
                {
                    var row = Row_At(rows_by_price, Row_Price_For(price_level.Price, row_size));
                    row.Volume += price_level.Volume;
                    row.Ask_Volume += price_level.Ask;
                    row.Bid_Volume += price_level.Bid;
                    added_any_level = true;
                }
            }
            catch { /* no footprint data for this candle: fall back below */ }

            if (!added_any_level && candle.Volume > 0)
            {
                // no per-price data: put the whole bar on its close, split by the bar's delta
                var row = Row_At(rows_by_price, Row_Price_For(candle.Close, row_size));
                row.Volume += candle.Volume;
                row.Ask_Volume += (candle.Volume + candle.Delta) / 2m;
                row.Bid_Volume += (candle.Volume - candle.Delta) / 2m;
            }
        }

        private static ProfileRow Row_At(Dictionary<decimal, ProfileRow> rows_by_price, decimal row_price)
        {
            if (!rows_by_price.TryGetValue(row_price, out var row))
            {
                row = new ProfileRow();
                rows_by_price[row_price] = row;
            }
            return row;
        }

        private void Compute_Levels(SessionProfile session)
        {
            session.Has_Levels = false;
            if (session.Rows_By_Price.Count == 0) return;

            var row_prices = session.Rows_By_Price.Keys.OrderBy(p => p).ToList();
            session.Total_Volume = 0; session.Total_Delta = 0; session.Max_Row_Volume = 0; session.Max_Row_Abs_Delta = 0;
            int poc_index = 0;
            for (int k = 0; k < row_prices.Count; k++)
            {
                var row = session.Rows_By_Price[row_prices[k]];
                session.Total_Volume += row.Volume;
                session.Total_Delta += row.Delta;
                if (row.Volume > session.Max_Row_Volume) { session.Max_Row_Volume = row.Volume; poc_index = k; }
                if (Math.Abs(row.Delta) > session.Max_Row_Abs_Delta) { session.Max_Row_Abs_Delta = Math.Abs(row.Delta); session.Max_Delta_Row_Price = row_prices[k]; }
            }

            // value area: grow out from the POC, adding the heavier neighbour each step
            decimal target_volume = session.Total_Volume * Value_Area_Percent / 100m;
            decimal included_volume = session.Rows_By_Price[row_prices[poc_index]].Volume;
            int low_index = poc_index, high_index = poc_index;
            while (included_volume < target_volume && (low_index > 0 || high_index < row_prices.Count - 1))
            {
                decimal volume_above = high_index < row_prices.Count - 1 ? session.Rows_By_Price[row_prices[high_index + 1]].Volume : -1;
                decimal volume_below = low_index > 0 ? session.Rows_By_Price[row_prices[low_index - 1]].Volume : -1;
                if (volume_above >= volume_below) { high_index++; included_volume += volume_above; }
                else { low_index--; included_volume += volume_below; }
            }

            session.Poc_Price = row_prices[poc_index];
            session.Vah_Price = row_prices[high_index];
            session.Val_Price = row_prices[low_index];
            session.Lowest_Row_Price = row_prices[0];
            session.Highest_Row_Price = row_prices[row_prices.Count - 1];
            session.Has_Levels = session.Max_Row_Volume > 0;
        }

        #endregion

        // =====================================================================
        #region Time helpers

        private DateTime? Session_Key_For(DateTime bar_time_utc)
        {
            DateTime time_et = To_Eastern(bar_time_utc);
            DateTime globex_date = time_et.AddHours(6).Date;   // Globex day starts 18:00 ET
            var time_of_day = time_et.TimeOfDay;
            bool is_rth = time_of_day >= new TimeSpan(9, 30, 0) && time_of_day < new TimeSpan(16, 0, 0);

            int block_minutes = Block_Minutes();
            if (block_minutes > 0)
            {
                // time blocks counted from the 18:00 ET Globex open, so hourly blocks land on the clock hour
                DateTime globex_open_et = globex_date.AddHours(-6);
                int minutes_since_open = (int)Math.Floor((time_et - globex_open_et).TotalMinutes);
                int block_number = minutes_since_open / block_minutes;
                return globex_open_et.AddMinutes(block_number * block_minutes);
            }

            switch (Profile_Period)
            {
                case ProfilePeriod.Rth_And_Eth_Split:
                    // ETH = 18:00 -> 9:30 (key at midnight), RTH = 9:30 -> 16:00 (key at noon of the same Globex date).
                    // The 16:00-18:00 close/halt window is left out so the ETH profile stays one continuous block.
                    if (is_rth) return globex_date.AddHours(12);
                    if (time_of_day >= new TimeSpan(16, 0, 0) && time_of_day < new TimeSpan(18, 0, 0)) return null;
                    return globex_date;
                case ProfilePeriod.Rth_Only:
                    return is_rth ? time_et.Date : (DateTime?)null;
                case ProfilePeriod.Week:
                    int days_since_monday = ((int)globex_date.DayOfWeek + 6) % 7;
                    return globex_date.AddDays(-days_since_monday);
                default:
                    return globex_date;
            }
        }

        // 0 = a session-type period (split / day / RTH / week)
        private int Block_Minutes()
        {
            switch (Profile_Period)
            {
                case ProfilePeriod.Every_5_Minutes: return 5;
                case ProfilePeriod.Every_15_Minutes: return 15;
                case ProfilePeriod.Every_30_Minutes: return 30;
                case ProfilePeriod.Every_Hour: return 60;
                case ProfilePeriod.Every_4_Hours: return 240;
                case ProfilePeriod.Custom_Minutes: return Custom_Period_Minutes;
                default: return 0;
            }
        }

        private string Segment_Name_For(DateTime session_key)
        {
            if (Block_Minutes() > 0)
            {
                // time-block keys are Eastern times: tag each block RTH or ETH by when it starts
                var block_start = session_key.TimeOfDay;
                return block_start >= new TimeSpan(9, 30, 0) && block_start < new TimeSpan(16, 0, 0) ? "RTH" : "ETH";
            }
            if (Profile_Period == ProfilePeriod.Rth_And_Eth_Split) return session_key.Hour == 12 ? "RTH" : "ETH";
            if (Profile_Period == ProfilePeriod.Rth_Only) return "RTH";
            return "";
        }

        private DateTime To_Eastern(DateTime bar_time_utc)
        {
            if (!_eastern_zone_checked)
            {
                _eastern_zone_checked = true;
                foreach (var zone_id in new[] { "Eastern Standard Time", "America/New_York" })
                {
                    try { _eastern_zone = TimeZoneInfo.FindSystemTimeZoneById(zone_id); break; } catch { }
                }
            }
            if (_eastern_zone != null)
            {
                try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(bar_time_utc, DateTimeKind.Utc), _eastern_zone); }
                catch { }
            }
            return bar_time_utc.AddHours(Fallback_Utc_Offset_Hours);
        }

        #endregion

        // =====================================================================
        #region Drawing

        private static readonly Color Muted_Text_Color = Color.FromArgb(150, 155, 165);

        // the picked color with the opacity from section 05 applied
        private static Color With_Opacity(Color color, int opacity_percent) =>
            Color.FromArgb(Math.Max(0, Math.Min(255, 255 * opacity_percent / 100)), color.R, color.G, color.B);
        private Color Delta_Fill(decimal row_delta, bool is_max_delta_row) =>
            With_Opacity(row_delta >= 0 ? Positive_Delta_Color : Negative_Delta_Color, is_max_delta_row ? Max_Delta_Row_Opacity_Percent : Delta_Opacity_Percent);

        protected override void OnRender(RenderContext context, DrawingLayouts layout)
        {
            if (ChartInfo == null || InstrumentInfo == null) return;
            var region = Container.Region;
            var font = new RenderFont("Arial", Font_Size);

            lock (_profile_lock)
            {
                var all_sessions = new List<SessionProfile>(_sessions);
                bool has_developing = _developing_snapshot != null;
                if (has_developing)
                {
                    if (all_sessions.Count > 0 && all_sessions[all_sessions.Count - 1].Session_Key == _developing_snapshot.Session_Key)
                        all_sessions[all_sessions.Count - 1] = _developing_snapshot;
                    else
                        all_sessions.Add(_developing_snapshot);
                }
                if (Show_Mode_Label)
                {
                    int rth_count = all_sessions.Count(s => s.Segment_Name == "RTH");
                    int eth_count = all_sessions.Count(s => s.Segment_Name == "ETH");
                    string mode_text = $"Volume + Delta Profile · {Profile_Period.ToString().Replace('_', ' ')} · {all_sessions.Count} profiles loaded";
                    if (Profile_Period == ProfilePeriod.Rth_And_Eth_Split)
                        mode_text += $" ({rth_count} RTH, {eth_count} ETH" + (eth_count == 0 ? " — no overnight bars on this chart" : "") + ")";
                    Draw_Text(context, mode_text, font, Muted_Text_Color, region.Left + 8, region.Bottom - context.MeasureString(mode_text, font).Height - 6);
                }
                if (all_sessions.Count == 0) return;

                int first_index_to_draw = Profiles_To_Show <= 0 ? 0 : Math.Max(0, all_sessions.Count - Profiles_To_Show);
                int previous_profile_right_x = int.MinValue;   // keeps a profile's delta from running into the profile before it
                for (int k = first_index_to_draw; k < all_sessions.Count; k++)
                {
                    bool is_developing = has_developing && k == all_sessions.Count - 1;
                    previous_profile_right_x = Draw_Session(context, all_sessions[k], is_developing, region, font, previous_profile_right_x);
                }

                if (Extend_Prior_Session_Levels)
                {
                    int newest_finished_index = has_developing ? all_sessions.Count - 2 : all_sessions.Count - 1;
                    if (Block_Minutes() > 0)
                    {
                        // time blocks: the block that just finished
                        if (newest_finished_index >= 0) Draw_Prior_Session_Levels(context, all_sessions[newest_finished_index], region, font, "p", false);
                    }
                    else if (Profile_Period == ProfilePeriod.Rth_And_Eth_Split)
                    {
                        // always: the last finished RTH day (pPOC / pVAH / pVAL)
                        for (int k = newest_finished_index; k >= 0; k--)
                            if (all_sessions[k].Segment_Name == "RTH") { Draw_Prior_Session_Levels(context, all_sessions[k], region, font, "p", false); break; }
                        // during RTH: the overnight session that just finished (onPOC / onVAH / onVAL, ONH / ONL)
                        if (newest_finished_index >= 0 && all_sessions[newest_finished_index].Segment_Name == "ETH")
                            Draw_Prior_Session_Levels(context, all_sessions[newest_finished_index], region, font, "on", Extend_Overnight_High_Low);
                    }
                    else if (newest_finished_index >= 0)
                        Draw_Prior_Session_Levels(context, all_sessions[newest_finished_index], region, font, "p", false);
                }

                if (Show_External_Profile) Draw_External_Profile(context, region, font);
            }
        }

        // =====================================================================
        // External profile: built from the bars in its range, rebuilt at most twice a second

        private SessionProfile _external_profile_cache;
        private DateTime _external_cache_built_utc = DateTime.MinValue;
        private string _external_cache_key = "";

        private bool Is_Rth_Bar(int bar_index)
        {
            var time_of_day = To_Eastern(GetCandle(bar_index).Time).TimeOfDay;
            return time_of_day >= new TimeSpan(9, 30, 0) && time_of_day < new TimeSpan(16, 0, 0);
        }

        private SessionProfile Get_External_Profile()
        {
            int last_bar = CurrentBar - 1;
            if (last_bar < 0) return null;
            int first_bar, end_bar;
            string range_label;

            switch (External_Range)
            {
                case ExternalProfileRange.Current_Globex_Day:
                {
                    end_bar = last_bar;
                    DateTime globex_date = To_Eastern(GetCandle(end_bar).Time).AddHours(6).Date;
                    first_bar = end_bar;
                    while (first_bar > 0 && To_Eastern(GetCandle(first_bar - 1).Time).AddHours(6).Date == globex_date) first_bar--;
                    range_label = "Globex day " + globex_date.ToString("ddd MM/dd", CultureInfo.InvariantCulture);
                    break;
                }
                case ExternalProfileRange.Current_Rth_Session:
                {
                    end_bar = last_bar;
                    while (end_bar >= 0 && !Is_Rth_Bar(end_bar)) end_bar--;   // overnight: use the latest finished RTH
                    if (end_bar < 0) return null;
                    DateTime rth_date = To_Eastern(GetCandle(end_bar).Time).Date;
                    first_bar = end_bar;
                    while (first_bar > 0 && Is_Rth_Bar(first_bar - 1) && To_Eastern(GetCandle(first_bar - 1).Time).Date == rth_date) first_bar--;
                    range_label = "RTH " + rth_date.ToString("ddd MM/dd", CultureInfo.InvariantCulture);
                    break;
                }
                default:
                    first_bar = Math.Max(0, FirstVisibleBarNumber);
                    end_bar = Math.Min(last_bar, LastVisibleBarNumber);
                    range_label = "Visible range";
                    break;
            }
            if (end_bar < first_bar) return null;

            string cache_key = $"{External_Range}|{first_bar}|{end_bar}|{Ticks_Per_Row}|{Value_Area_Percent}";
            bool range_changed = cache_key != _external_cache_key;
            bool is_stale = DateTime.UtcNow - _external_cache_built_utc > TimeSpan.FromMilliseconds(500);
            if (_external_profile_cache != null && !range_changed && !is_stale) return _external_profile_cache;

            var profile = new SessionProfile { Start_Bar = first_bar, End_Bar = end_bar, Segment_Name = range_label };
            for (int bar_index = first_bar; bar_index <= end_bar; bar_index++)
                Add_Candle_To_Rows(GetCandle(bar_index), profile);
            Compute_Levels(profile);

            _external_profile_cache = profile;
            _external_cache_key = cache_key;
            _external_cache_built_utc = DateTime.UtcNow;
            return profile;
        }

        private void Draw_External_Profile(RenderContext context, Rectangle region, RenderFont font)
        {
            var profile = Get_External_Profile();
            if (profile == null || !profile.Has_Levels) return;

            int delta_width = External_Width_Pixels * Delta_Side_Percent / 100;
            int volume_width = External_Width_Pixels - delta_width;
            int axis_x = External_Side == ExternalProfileSide.Left
                ? region.Left + External_Edge_Margin_Pixels + delta_width
                : region.Right - External_Edge_Margin_Pixels - volume_width;

            if (External_Background_Opacity_Percent > 0)
                context.FillRectangle(With_Opacity(Color.Black, External_Background_Opacity_Percent),
                    new Rectangle(axis_x - delta_width - 2, region.Top, External_Width_Pixels + 4, region.Height));

            var layout = new ExternalLayout { Axis_X = axis_x, Delta_Width = delta_width, Volume_Width = volume_width, Label = profile.Segment_Name };
            Draw_Session(context, profile, false, region, font, int.MinValue, layout);
        }

        private int Bar_Spacing_Pixels()
        {
            int first_bar = Math.Max(0, FirstVisibleBarNumber);
            if (first_bar + 1 > CurrentBar - 1) return 6;
            return Math.Max(1, ChartInfo.GetXByBar(first_bar + 1) - ChartInfo.GetXByBar(first_bar));
        }

        // returns the right edge of this profile's volume bars, so the next profile's delta can stay clear of it
        private class ExternalLayout
        {
            public int Axis_X, Delta_Width, Volume_Width;
            public string Label;
        }

        private int Draw_Session(RenderContext context, SessionProfile session, bool is_developing, Rectangle region, RenderFont font, int previous_profile_right_x, ExternalLayout external = null)
        {
            if (!session.Has_Levels) return previous_profile_right_x;

            decimal tick_size = Tick_Size();
            decimal row_size = Row_Size();
            int bar_spacing = Bar_Spacing_Pixels();

            // horizontal layout: [ delta grows left | axis | volume grows right ]
            int left_x = ChartInfo.GetXByBar(session.Start_Bar);
            int right_x = ChartInfo.GetXByBar(session.End_Bar) + bar_spacing;
            int session_width = Math.Max(1, right_x - left_x);
            int profile_width = session_width * Profile_Width_Percent / 100;
            if (is_developing) profile_width = Math.Max(profile_width, Developing_Minimum_Width_Pixels);
            int delta_width = profile_width * Delta_Side_Percent / 100;
            int volume_width = profile_width - delta_width;
            int axis_x;

            bool draw_at_right_edge = external == null && is_developing && Live_Profile_At_Right_Edge;
            if (external != null)
            {
                // external profile pinned to a side of the chart window, not to its candles
                axis_x = external.Axis_X;
                delta_width = external.Delta_Width;
                volume_width = external.Volume_Width;
                left_x = axis_x - delta_width;
                right_x = axis_x + volume_width;
            }
            else if (draw_at_right_edge)
            {
                // live profile parked in the empty space at the right of the chart
                volume_width = Developing_Minimum_Width_Pixels * (100 - Delta_Side_Percent) / 100;
                delta_width = Developing_Minimum_Width_Pixels - volume_width;
                axis_x = region.Right - Right_Edge_Margin_Pixels - volume_width;
            }
            else if (Profile_Placement == ProfilePlacement.Delta_Behind_Session_Start)
            {
                // like the built-in profile/TPO: starts at the session's first candle; delta sits behind it
                axis_x = left_x;
                if (previous_profile_right_x != int.MinValue)
                    delta_width = Math.Max(0, Math.Min(delta_width, axis_x - previous_profile_right_x - 3));
            }
            else
            {
                axis_x = left_x + delta_width;
            }
            int profile_right_x = axis_x + volume_width;

            bool is_visible = external != null || draw_at_right_edge || !(session.End_Bar < FirstVisibleBarNumber || session.Start_Bar > LastVisibleBarNumber);
            if (!is_visible) return profile_right_x;

            // vertical layout
            int pixels_per_tick = Math.Max(1, Math.Abs(ChartInfo.GetYByPrice(session.Poc_Price) - ChartInfo.GetYByPrice(session.Poc_Price + tick_size)));
            int row_height = pixels_per_tick * Ticks_Per_Row;
            int bar_height = Math.Max(1, row_height - (Show_Row_Gap && row_height >= 4 ? 1 : 0));
            int text_height = context.MeasureString("0", font).Height;
            bool draw_row_numbers = Show_Row_Numbers && bar_height >= text_height;

            decimal delta_scale = Delta_Scale == DeltaScaleMode.Same_Scale_As_Volume ? session.Max_Row_Volume : session.Max_Row_Abs_Delta;
            if (delta_scale <= 0) delta_scale = 1;
            bool is_eth_profile = external == null && Use_Eth_Colors && session.Segment_Name == "ETH";

            // shaded box covering this profile's time block and price range (drawn first, so it sits behind)
            if (external == null && Show_Block_Background && Block_Background_Opacity_Percent > 0 && session.Has_Range)
            {
                int y_box_top = ChartInfo.GetYByPrice(session.Session_High);
                int y_box_bottom = ChartInfo.GetYByPrice(session.Session_Low) + pixels_per_tick;
                int box_right_x = draw_at_right_edge ? right_x : Math.Max(right_x, is_developing ? axis_x + volume_width : right_x);
                context.FillRectangle(With_Opacity(Block_Background_Color, Block_Background_Opacity_Percent),
                    new Rectangle(left_x, Math.Min(y_box_top, y_box_bottom), Math.Max(1, box_right_x - left_x), Math.Max(1, Math.Abs(y_box_bottom - y_box_top))));
            }

            foreach (var pair in session.Rows_By_Price)
            {
                decimal row_price = pair.Key;
                var row = pair.Value;
                int y_top = ChartInfo.GetYByPrice(row_price + row_size - tick_size);
                if (y_top > region.Bottom || y_top + row_height < region.Top) continue;

                // volume side
                bool is_poc_row = row_price == session.Poc_Price;
                bool in_value_area = row_price >= session.Val_Price && row_price <= session.Vah_Price;
                int volume_length = (int)(volume_width * row.Volume / session.Max_Row_Volume);
                if (volume_length > 0)
                {
                    var inside_color = is_eth_profile ? Eth_Volume_Inside_Value_Color : Volume_Inside_Value_Color;
                    var outside_color = is_eth_profile ? Eth_Volume_Outside_Value_Color : Volume_Outside_Value_Color;
                    var volume_color = is_poc_row && Show_Poc ? With_Opacity(Poc_Color, Poc_Row_Opacity_Percent)
                                     : in_value_area ? With_Opacity(inside_color, Volume_Inside_Value_Opacity_Percent)
                                     : With_Opacity(outside_color, Volume_Outside_Value_Opacity_Percent);
                    context.FillRectangle(volume_color, new Rectangle(axis_x, y_top, volume_length, bar_height));
                }

                // delta side
                decimal row_delta = row.Delta;
                int delta_length = Math.Min(delta_width, (int)(delta_width * Math.Abs(row_delta) / delta_scale));
                bool is_max_delta_row = row_price == session.Max_Delta_Row_Price;
                if (delta_length > 0)
                {
                    var delta_rectangle = new Rectangle(axis_x - delta_length, y_top, delta_length, bar_height);
                    context.FillRectangle(Delta_Fill(row_delta, is_max_delta_row && Show_Max_Delta_Row), delta_rectangle);
                    if (is_max_delta_row && Show_Max_Delta_Row)
                        context.DrawRectangle(new RenderPen(Max_Delta_Outline_Color, 1), delta_rectangle);
                }

                if (draw_row_numbers)
                {
                    string volume_text = Short_Number(row.Volume);
                    Draw_Text(context, volume_text, font, Text_Color, axis_x + 2, y_top + (bar_height - text_height) / 2);
                    if (row_delta != 0)
                    {
                        string delta_text = (row_delta > 0 ? "+" : "") + Short_Number(row_delta);
                        int delta_text_width = context.MeasureString(delta_text, font).Width;
                        Draw_Text(context, delta_text, font, Text_Color, axis_x - delta_text_width - 3, y_top + (bar_height - text_height) / 2);
                    }
                }
            }

            // center axis
            int y_profile_top = ChartInfo.GetYByPrice(session.Highest_Row_Price + row_size - tick_size);
            int y_profile_bottom = ChartInfo.GetYByPrice(session.Lowest_Row_Price) + pixels_per_tick;
            if (Axis_Opacity_Percent > 0)
                context.DrawLine(new RenderPen(With_Opacity(Axis_Color, Axis_Opacity_Percent), 1), axis_x, y_profile_top, axis_x, y_profile_bottom);

            // level lines across the session
            int line_end_x = draw_at_right_edge ? region.Right - Right_Edge_Margin_Pixels
                           : is_developing ? Math.Max(right_x, axis_x + volume_width) : right_x;
            int text_x = Math.Min(left_x, axis_x - delta_width) + 2;
            if (draw_at_right_edge) text_x = axis_x - delta_width + 2;
            if (external != null) { line_end_x = right_x; text_x = left_x + 2; }
            var poc_line_color = With_Opacity(Poc_Color, Level_Line_Opacity_Percent);
            var value_line_color = With_Opacity(Value_Line_Color, Level_Line_Opacity_Percent);
            if (Show_Poc) Draw_Row_Line(context, session.Poc_Price, poc_line_color, Poc_Line_Width, left_x, line_end_x, row_size, tick_size, pixels_per_tick);
            if (Show_Value_Area_Lines)
            {
                Draw_Row_Line(context, session.Vah_Price, value_line_color, Value_Line_Width, left_x, line_end_x, row_size, tick_size, pixels_per_tick);
                Draw_Row_Line(context, session.Val_Price, value_line_color, Value_Line_Width, left_x, line_end_x, row_size, tick_size, pixels_per_tick);
            }

            // label above the profile: "RTH Mon 11/09" / "ETH Mon 11/09"
            if (Show_Segment_Labels)
            {
                string segment_text = session.Segment_Name == "" ? "" : session.Segment_Name + " ";
                string when_text = Block_Minutes() > 0
                    ? session.Session_Key.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : session.Session_Key.Date.ToString("ddd MM/dd", CultureInfo.InvariantCulture);
                string label_text = external != null ? external.Label
                    : (Block_Minutes() > 0 ? when_text : segment_text + when_text) + (is_developing ? " (live)" : "");
                var label_size = context.MeasureString(label_text, font);
                Draw_Text(context, label_text, font, Segment_Label_Color, text_x, y_profile_top - label_size.Height - 3);
            }

            // totals under the profile
            if (Show_Session_Totals)
            {
                string segment_prefix = session.Segment_Name == "" ? "" : session.Segment_Name + "   ";
                string totals_text = $"{segment_prefix}Vol {Short_Number(session.Total_Volume)}   Δ {(session.Total_Delta > 0 ? "+" : "")}{Short_Number(session.Total_Delta)}";
                var totals_color = With_Opacity(session.Total_Delta >= 0 ? Positive_Delta_Color : Negative_Delta_Color, 100);
                Draw_Text(context, totals_text, font, totals_color, text_x, y_profile_bottom + 3);
            }
            return profile_right_x;
        }

        // line through the middle of a row
        private void Draw_Row_Line(RenderContext context, decimal row_price, Color color, int width, int x_from, int x_to, decimal row_size, decimal tick_size, int pixels_per_tick)
        {
            int y_top = ChartInfo.GetYByPrice(row_price + row_size - tick_size);
            int y_bottom = ChartInfo.GetYByPrice(row_price) + pixels_per_tick;
            int y_middle = (y_top + y_bottom) / 2;
            context.DrawLine(new RenderPen(color, width), x_from, y_middle, x_to, y_middle);
        }

        private void Draw_Prior_Session_Levels(RenderContext context, SessionProfile prior_session, Rectangle region, RenderFont font, string label_prefix, bool include_high_low)
        {
            if (!prior_session.Has_Levels) return;
            decimal tick_size = Tick_Size();
            decimal row_size = Row_Size();
            int pixels_per_tick = Math.Max(1, Math.Abs(ChartInfo.GetYByPrice(prior_session.Poc_Price) - ChartInfo.GetYByPrice(prior_session.Poc_Price + tick_size)));
            int x_from = Math.Max(region.Left, ChartInfo.GetXByBar(prior_session.End_Bar) + Bar_Spacing_Pixels());
            if (x_from >= region.Right) return;

            void Extend(string name, decimal row_price, Color color, int width)
            {
                var faded_color = With_Opacity(color, Extended_Line_Opacity_Percent);
                Draw_Row_Line(context, row_price, faded_color, width, x_from, region.Right, row_size, tick_size, pixels_per_tick);
                int y_middle = (ChartInfo.GetYByPrice(row_price + row_size - tick_size) + ChartInfo.GetYByPrice(row_price) + pixels_per_tick) / 2;
                string label = $"{name} {(row_price + row_size / 2m).ToString("0.##", CultureInfo.InvariantCulture)}";
                var label_size = context.MeasureString(label, font);
                Draw_Text(context, label, font, faded_color, region.Right - label_size.Width - 6, y_middle - label_size.Height - 1);
            }

            if (Extend_Previous_Poc) Extend(label_prefix + "POC", prior_session.Poc_Price, Poc_Color, 1);
            if (Extend_Previous_Vah) Extend(label_prefix + "VAH", prior_session.Vah_Price, Value_Line_Color, 1);
            if (Extend_Previous_Val) Extend(label_prefix + "VAL", prior_session.Val_Price, Value_Line_Color, 1);

            if (include_high_low && prior_session.Has_Range)
            {
                // exact prices, not rows
                void Extend_Exact(string name, decimal price)
                {
                    var faded_color = With_Opacity(Overnight_Range_Color, Extended_Line_Opacity_Percent);
                    int y_middle = ChartInfo.GetYByPrice(price) + pixels_per_tick / 2;
                    context.DrawLine(new RenderPen(faded_color, 1), x_from, y_middle, region.Right, y_middle);
                    string label = $"{name} {price.ToString("0.##", CultureInfo.InvariantCulture)}";
                    var label_size = context.MeasureString(label, font);
                    Draw_Text(context, label, font, faded_color, region.Right - label_size.Width - 6, y_middle - label_size.Height - 1);
                }
                Extend_Exact("ONH", prior_session.Session_High);
                Extend_Exact("ONL", prior_session.Session_Low);
            }
        }

        private void Draw_Text(RenderContext context, string text, RenderFont font, Color color, int x, int y)
        {
            var size = context.MeasureString(text, font);
            context.DrawString(text, font, color, new Rectangle(x, y, size.Width + 2, size.Height));
        }

        private static string Short_Number(decimal value)
        {
            decimal absolute_value = Math.Abs(value);
            string sign = value < 0 ? "-" : "";
            if (absolute_value >= 1_000_000m) return sign + (absolute_value / 1_000_000m).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            if (absolute_value >= 10_000m) return sign + (absolute_value / 1_000m).ToString("0", CultureInfo.InvariantCulture) + "K";
            if (absolute_value >= 1_000m) return sign + (absolute_value / 1_000m).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return sign + absolute_value.ToString("0", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
