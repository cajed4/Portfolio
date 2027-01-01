// Absorption Zones — ATAS X indicator (1-minute NQ / MNQ)
// DETECTION ONLY. Finds absorption and exhaustion on the 1-minute footprint, boxes each print
// as a zone and labels the levels it sits on. It does not make trade ideas: no entries, stops,
// targets or sizing. It never places, moves or cancels orders.
// Every candidate is written to a CSV log (with how price behaved around the zone afterwards)
// so the detection can be studied later.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ATAS.DataFeedsCore;
using ATAS.Indicators;
using ATAS.Indicators.Drawing;
using OFT.Rendering.Context;
using OFT.Rendering.Tools;
using TradeDirection = ATAS.Indicators.TradeDirection;

namespace CustomIndicators
{
    public enum ZoneLevelFilterMode { KeyLevelPlusValueEdge, AnyKeyLevel, Anywhere }
    public enum ZonePanelCorner { TopLeft, TopRight, BottomLeft, BottomRight }
    public enum ZoneGexSourceMode { ManualOnly, GexbotApi }
    public enum ZoneGexExpiryChoice { Zero, NextExpiry, Full }

    [DisplayName("Absorption Zones")]
    public class AbsorptionZones : Indicator
    {
        // =====================================================================
        #region Settings

        // ---- 01. Detection
        [Display(Name = "Detect absorption", GroupName = "01. Detection", Order = 1)]
        public bool Detect_Absorption { get; set; } = true;
        [Display(Name = "Detect exhaustion", GroupName = "01. Detection", Order = 2)]
        public bool Detect_Exhaustion { get; set; } = true;
        [Display(Name = "Extreme band (ticks)", GroupName = "01. Detection", Order = 3), Range(1, 40)]
        public int Extreme_Band_Ticks { get; set; } = 6;
        [Display(Name = "Baseline bars for level average", GroupName = "01. Detection", Order = 4), Range(5, 300)]
        public int Baseline_Bars { get; set; } = 30;
        [Display(Name = "Push lookback (bars)", GroupName = "01. Detection", Order = 5), Range(1, 30)]
        public int Push_Lookback_Bars { get; set; } = 5;
        [Display(Name = "Absorption heavy multiplier (x level average)", GroupName = "01. Detection", Order = 6)]
        public decimal Absorption_Heavy_Multiplier { get; set; } = 2.5m;
        [Display(Name = "Absorption min band delta (share of band volume)", GroupName = "01. Detection", Order = 7)]
        public decimal Absorption_Min_Band_Delta { get; set; } = 0.25m;
        [Display(Name = "Absorption min close location (0-1)", GroupName = "01. Detection", Order = 8)]
        public decimal Absorption_Min_Close_Location { get; set; } = 0.5m;
        [Display(Name = "Follow-through allowed (ticks)", GroupName = "01. Detection", Order = 9), Range(0, 40)]
        public int Follow_Through_Ticks { get; set; } = 2;
        [Display(Name = "Cluster level multiplier (x level average)", GroupName = "01. Detection", Order = 10)]
        public decimal Cluster_Level_Multiplier { get; set; } = 1.5m;
        [Display(Name = "Exhaustion low ticks", GroupName = "01. Detection", Order = 11), Range(1, 10)]
        public int Exhaustion_Low_Ticks { get; set; } = 2;
        [Display(Name = "Exhaustion max low volume (x level average, per level)", GroupName = "01. Detection", Order = 12)]
        public decimal Exhaustion_Max_Low_Volume_Ratio { get; set; } = 0.15m;
        [Display(Name = "Exhaustion fade % vs previous push bar", GroupName = "01. Detection", Order = 13), Range(0, 100)]
        public int Exhaustion_Fade_Percent { get; set; } = 30;
        [Display(Name = "Min zone height (ticks)", GroupName = "01. Detection", Order = 14), Range(1, 100)]
        public int Min_Zone_Height_Ticks { get; set; } = 4;
        [Display(Name = "Max zone height (points)", GroupName = "01. Detection", Order = 15)]
        public decimal Max_Zone_Height_Points { get; set; } = 12m;

        // ---- 02. Big trades
        [Display(Name = "Big trade size, New York (contracts)", GroupName = "02. Big trades", Order = 1), Range(1, 100000)]
        public int Big_Trade_Size_New_York { get; set; } = 50;
        [Display(Name = "Big trade size, London (contracts)", GroupName = "02. Big trades", Order = 2), Range(1, 100000)]
        public int Big_Trade_Size_London { get; set; } = 30;
        [Display(Name = "Big trade size, Asia (contracts)", GroupName = "02. Big trades", Order = 3), Range(1, 100000)]
        public int Big_Trade_Size_Asia { get; set; } = 15;
        [Display(Name = "Days of big trades to load", GroupName = "02. Big trades", Order = 4), Range(1, 10)]
        public int Big_Trade_Days_To_Load { get; set; } = 2;

        // ---- 03. Levels
        [Display(Name = "Level filter mode", GroupName = "03. Levels", Order = 1)]
        public ZoneLevelFilterMode Level_Filter_Mode { get; set; } = ZoneLevelFilterMode.KeyLevelPlusValueEdge;
        [Display(Name = "Level tolerance, value edge (points)", GroupName = "03. Levels", Order = 2)]
        public decimal Level_Tolerance_Points { get; set; } = 4m;
        [Display(Name = "Confluence width, key level (points)", GroupName = "03. Levels", Order = 3)]
        public decimal Confluence_Width_Points { get; set; } = 10m;
        [Display(Name = "Include POC as a value edge", GroupName = "03. Levels", Order = 4)]
        public bool Include_POC { get; set; } = false;
        [Display(Name = "Require edge direction (selling at VAL, buying at VAH)", GroupName = "03. Levels", Order = 5)]
        public bool Require_Edge_Direction { get; set; } = false;
        [Display(Name = "Value area %", GroupName = "03. Levels", Order = 6), Range(50, 90)]
        public int Value_Area_Percent { get; set; } = 70;
        [Display(Name = "Use developing session value", GroupName = "03. Levels", Order = 7)]
        public bool Use_Session_Value { get; set; } = true;
        [Display(Name = "Use prior day value", GroupName = "03. Levels", Order = 8)]
        public bool Use_Prior_Day_Value { get; set; } = true;
        [Display(Name = "Use 1-hour profiles", GroupName = "03. Levels", Order = 9)]
        public bool Use_Hourly_Profiles { get; set; } = true;
        [Display(Name = "1-hour profiles to keep", GroupName = "03. Levels", Order = 10), Range(1, 6)]
        public int Hourly_Profiles_To_Keep { get; set; } = 3;
        [Display(Name = "Use 15-minute profiles", GroupName = "03. Levels", Order = 11)]
        public bool Use_15m_Profiles { get; set; } = false;
        [Display(Name = "15-minute profiles to keep", GroupName = "03. Levels", Order = 12), Range(1, 8)]
        public int Quarter_Hour_Profiles_To_Keep { get; set; } = 2;
        [Display(Name = "Use weekly value (developing, week from Sun 18:00)", GroupName = "03. Levels", Order = 13)]
        public bool Use_Weekly_Value { get; set; } = true;
        [Display(Name = "Use prior week value", GroupName = "03. Levels", Order = 14)]
        public bool Use_Prior_Week_Value { get; set; } = true;
        [Display(Name = "Use 4-hour profiles", GroupName = "03. Levels", Order = 15)]
        public bool Use_4h_Profiles { get; set; } = true;
        [Display(Name = "4-hour profiles to keep", GroupName = "03. Levels", Order = 16), Range(1, 6)]
        public int Four_Hour_Profiles_To_Keep { get; set; } = 1;
        [Display(Name = "4-hour range midpoint as a key level", GroupName = "03. Levels", Order = 17)]
        public bool Use_4h_Mid { get; set; } = true;
        [Display(Name = "Two stacked value edges count as confluence", GroupName = "03. Levels", Order = 18)]
        public bool Count_Stacked_Value_Edges { get; set; } = true;
        [Display(Name = "Stack tolerance (points)", GroupName = "03. Levels", Order = 19)]
        public decimal Stack_Tolerance_Points { get; set; } = 3m;
        [Display(Name = "Open: Globex 18:00", GroupName = "03. Levels", Order = 20)]
        public bool Open_Globex { get; set; } = true;
        [Display(Name = "Open: Asia 20:00", GroupName = "03. Levels", Order = 21)]
        public bool Open_Asia { get; set; } = true;
        [Display(Name = "Open: true day 00:00", GroupName = "03. Levels", Order = 22)]
        public bool Open_True_Day { get; set; } = true;
        [Display(Name = "Open: 8:30", GroupName = "03. Levels", Order = 23)]
        public bool Open_0830 { get; set; } = false;
        [Display(Name = "Open: RTH 9:30", GroupName = "03. Levels", Order = 24)]
        public bool Open_Rth { get; set; } = true;
        [Display(Name = "Open: 10:00", GroupName = "03. Levels", Order = 25)]
        public bool Open_1000 { get; set; } = true;
        [Display(Name = "Session high / low (15+ min old)", GroupName = "03. Levels", Order = 26)]
        public bool Use_Session_High_Low { get; set; } = true;
        [Display(Name = "Prior day high / low / RTH close", GroupName = "03. Levels", Order = 27)]
        public bool Use_Prior_Day_Levels { get; set; } = true;
        [Display(Name = "Overnight high / low (RTH)", GroupName = "03. Levels", Order = 28)]
        public bool Use_Overnight_High_Low { get; set; } = true;
        [Display(Name = "Session VWAP as a key level", GroupName = "03. Levels", Order = 29)]
        public bool Use_Vwap { get; set; } = false;
        [Display(Name = "Manual level 1 (0 = off)", GroupName = "03. Levels", Order = 30)]
        public decimal Manual_Level_1 { get; set; }
        [Display(Name = "Manual level 2 (0 = off)", GroupName = "03. Levels", Order = 31)]
        public decimal Manual_Level_2 { get; set; }
        [Display(Name = "Manual level 3 (0 = off)", GroupName = "03. Levels", Order = 32)]
        public decimal Manual_Level_3 { get; set; }
        [Display(Name = "Manual level 4 (0 = off)", GroupName = "03. Levels", Order = 33)]
        public decimal Manual_Level_4 { get; set; }
        [Display(Name = "Manual call wall (0 = off)", GroupName = "03. Levels", Order = 34)]
        public decimal Manual_Call_Wall { get; set; }
        [Display(Name = "Manual put wall (0 = off)", GroupName = "03. Levels", Order = 35)]
        public decimal Manual_Put_Wall { get; set; }
        [Display(Name = "Manual gamma flip (0 = off)", GroupName = "03. Levels", Order = 36)]
        public decimal Manual_Gamma_Flip { get; set; }
        [Display(Name = "UTC offset if time zone lookup fails", GroupName = "03. Levels", Order = 40), Range(-12, 14)]
        public int Fallback_Utc_Offset_Hours { get; set; } = -5;

        // ---- 03b. Gexbot (optional, off by default)
        private ZoneGexSourceMode _gex_mode = ZoneGexSourceMode.ManualOnly;
        private string _gex_api_key = "", _gex_ticker_a = "NQ_NDX", _gex_ticker_b = "QQQ";
        private bool _gex_use_b = false;
        private ZoneGexExpiryChoice _gex_expiry = ZoneGexExpiryChoice.Zero;
        private int _gex_refresh_seconds = 30;

        [Display(Name = "Gamma source", GroupName = "03b. Gexbot", Order = 1)]
        public ZoneGexSourceMode Gex_Mode { get => _gex_mode; set { _gex_mode = value; Restart_Gex_Polling(); } }
        [Display(Name = "Gexbot API key", GroupName = "03b. Gexbot", Order = 2)]
        public string Gex_Api_Key { get => _gex_api_key; set { _gex_api_key = (value ?? "").Trim(); Restart_Gex_Polling(); } }
        [Display(Name = "Ticker A (NQ_NDX = already NQ prices)", GroupName = "03b. Gexbot", Order = 3)]
        public string Gex_Ticker_A { get => _gex_ticker_a; set { _gex_ticker_a = (value ?? "").Trim(); Restart_Gex_Polling(); } }
        [Display(Name = "Use ticker B", GroupName = "03b. Gexbot", Order = 4)]
        public bool Gex_Use_Ticker_B { get => _gex_use_b; set { _gex_use_b = value; Restart_Gex_Polling(); } }
        [Display(Name = "Ticker B (QQQ, converted to chart price)", GroupName = "03b. Gexbot", Order = 5)]
        public string Gex_Ticker_B { get => _gex_ticker_b; set { _gex_ticker_b = (value ?? "").Trim(); Restart_Gex_Polling(); } }
        [Display(Name = "Expiry", GroupName = "03b. Gexbot", Order = 6)]
        public ZoneGexExpiryChoice Gex_Expiry { get => _gex_expiry; set { _gex_expiry = value; Restart_Gex_Polling(); } }
        [Display(Name = "Refresh every (seconds)", GroupName = "03b. Gexbot", Order = 7), Range(5, 3600)]
        public int Gex_Refresh_Seconds { get => _gex_refresh_seconds; set { _gex_refresh_seconds = value; Restart_Gex_Polling(); } }

        // ---- 03c. Detection windows (ET). Prints outside are logged, not drawn.
        [Display(Name = "Only show zones inside these windows", GroupName = "03c. Detection windows (ET)", Order = 1)]
        public bool Use_Trade_Windows { get; set; } = true;
        [Display(Name = "Asia window on", GroupName = "03c. Detection windows (ET)", Order = 2)]
        public bool Asia_Window_On { get; set; } = true;
        [Display(Name = "Asia start (HHMM)", GroupName = "03c. Detection windows (ET)", Order = 3), Range(0, 2359)]
        public int Asia_Window_Start { get; set; } = 2030;
        [Display(Name = "Asia end (HHMM)", GroupName = "03c. Detection windows (ET)", Order = 4), Range(0, 2359)]
        public int Asia_Window_End { get; set; } = 2200;
        [Display(Name = "New York window on", GroupName = "03c. Detection windows (ET)", Order = 5)]
        public bool New_York_Window_On { get; set; } = true;
        [Display(Name = "New York start (HHMM)", GroupName = "03c. Detection windows (ET)", Order = 6), Range(0, 2359)]
        public int New_York_Window_Start { get; set; } = 800;
        [Display(Name = "New York end (HHMM)", GroupName = "03c. Detection windows (ET)", Order = 7), Range(0, 2359)]
        public int New_York_Window_End { get; set; } = 1100;
        [Display(Name = "London window on", GroupName = "03c. Detection windows (ET)", Order = 8)]
        public bool London_Window_On { get; set; } = false;
        [Display(Name = "London start (HHMM)", GroupName = "03c. Detection windows (ET)", Order = 9), Range(0, 2359)]
        public int London_Window_Start { get; set; } = 300;
        [Display(Name = "London end (HHMM)", GroupName = "03c. Detection windows (ET)", Order = 10), Range(0, 2359)]
        public int London_Window_End { get; set; } = 500;

        // ---- 04. Zone life
        [Display(Name = "Zone stays on the chart for (minutes, 0 = rest of session)", GroupName = "04. Zone life", Order = 1), Range(0, 1440)]
        public int Zone_Life_Minutes { get; set; } = 0;
        [Display(Name = "Zone breaks on a close this many ticks through it", GroupName = "04. Zone life", Order = 2), Range(0, 40)]
        public int Break_Ticks { get; set; } = 1;

        // ---- 05. Display
        [Display(Name = "Show past zones (sessions back)", GroupName = "05. Display", Order = 1), Range(0, 10)]
        public int Show_Past_Sessions { get; set; } = 1;
        [Display(Name = "Show broken / expired zones", GroupName = "05. Display", Order = 2)]
        public bool Show_Finished_Zones { get; set; } = true;
        [Display(Name = "Show footprint stats on the label", GroupName = "05. Display", Order = 3)]
        public bool Show_Zone_Stats { get; set; } = true;
        [Display(Name = "Show panel", GroupName = "05. Display", Order = 4)]
        public bool Show_Panel { get; set; } = true;
        [Display(Name = "Panel position", GroupName = "05. Display", Order = 5)]
        public ZonePanelCorner Panel_Position { get; set; } = ZonePanelCorner.BottomLeft;
        [Display(Name = "Font size", GroupName = "05. Display", Order = 6), Range(7, 20)]
        public int Font_Size { get; set; } = 9;

        // ---- 06. Alerts
        [Display(Name = "Alert when a zone is confirmed", GroupName = "06. Alerts", Order = 1)]
        public bool Alert_On_Confirmed { get; set; } = true;
        [Display(Name = "Alert when a zone breaks", GroupName = "06. Alerts", Order = 2)]
        public bool Alert_On_Broken { get; set; } = false;
        [Display(Name = "Alert sound file", GroupName = "06. Alerts", Order = 3)]
        public string Alert_Sound_File { get; set; } = "alert1";

        // ---- 07. Logging
        [Display(Name = "Write zone log (CSV)", GroupName = "07. Logging", Order = 1)]
        public bool Write_Zone_Log { get; set; } = true;
        [Display(Name = "Log folder (blank = Documents/AbsorptionZones)", GroupName = "07. Logging", Order = 2)]
        public string Zone_Log_Folder { get; set; } = "";
        [Display(Name = "Log prints that failed the level filter / window", GroupName = "07. Logging", Order = 3)]
        public bool Log_Rejected_Candidates { get; set; } = true;

        #endregion

        // =====================================================================
        #region Types

        private class Level_Point
        {
            public string Name;
            public string Source;        // which profile or level family it came from (Weekly, Session, 1H 22:00, ...)
            public bool Is_Value_Edge;   // VAH / VAL / POC
            public int Edge_Side;        // +1 upper (VAH), -1 lower (VAL), 0 POC or key level
            public decimal Price;
        }

        private class Footprint_Level
        {
            public decimal Price, Bid, Ask, Volume;
        }

        private class Rolling_Profile
        {
            public int Period_Minutes;
            public DateTime Key = DateTime.MinValue;
            public decimal High, Low;
            public readonly Dictionary<decimal, decimal> Volume_By_Price = new Dictionary<decimal, decimal>();
            public readonly List<(string label, decimal vah, decimal val, decimal poc)> Completed = new List<(string, decimal, decimal, decimal)>();
            public decimal Last_Completed_Mid;
        }

        private class Big_Trade_Print
        {
            public decimal Volume;
            public int Direction;
            public decimal Price;
        }

        // Direction +1 = the print is at a LOW (selling absorbed / selling exhausted);
        // Direction -1 = the print is at a HIGH (buying absorbed / buying exhausted).
        private class Absorption_Zone
        {
            public int Zone_Id;
            public string Zone_Type;          // absorption | exhaustion
            public int Direction;
            public int Formed_Bar, Last_Candidate_Bar;
            public DateTime Formed_Et;
            public string Session_Name;
            public int Session_Index;
            public decimal Bar_Low, Bar_High, Bar_Close;
            public decimal Zone_Bottom, Zone_Top;
            public decimal Band_Volume, Band_Bid, Band_Ask, Band_Delta, Level_Average, Heavy_Ratio, Close_Location;
            public decimal Big_Trade_Contracts_In_Band, Low_Volume_Ratio, Fade_Percent;
            public bool Needs_Next_Bar_Hold;
            public bool Passed_Level_Filter, Passed_Strict_Filter;
            public List<string> Value_Edge_Names = new List<string>();
            public List<string> Key_Level_Names = new List<string>();
            public decimal Nearest_Edge_Distance = -1, Nearest_Key_Distance = -1;
            public string Value_Context = "";

            public string State = "forming";  // forming, active, broken, expired, rejected, filtered, outside_window
            public int Confirmed_Bar = -1, Final_Bar = -1;
            public DateTime Confirmed_Et;
            public decimal Confirm_Close;
            public int Retests, Holds;
            public bool Was_Away;
            public decimal Move_Away, Move_Through;
            public decimal Move_Away_30, Move_Through_30, Move_Away_60, Move_Through_60;
            public bool Snapshot_30_Done, Snapshot_60_Done;
            public decimal Minutes_Active;
            public bool Logged;

            public bool Is_Final => State != "forming" && State != "active";
            public string Side_Text => Zone_Type == "absorption"
                ? (Direction == 1 ? "sellers absorbed" : "buyers absorbed")
                : (Direction == 1 ? "selling exhausted" : "buying exhausted");
        }

        #endregion

        // =====================================================================
        #region State

        private int _last_processed_bar = -1;
        private bool? _is_one_minute_chart;
        private TimeZoneInfo _eastern_zone;
        private bool _eastern_zone_checked;
        private decimal _last_close;

        // session (Globex day, rolls at 18:00 ET)
        private DateTime _session_key = DateTime.MinValue;
        private int _session_index;
        private int _session_start_bar;
        private bool _session_has_bars;
        private decimal _session_high, _session_low;
        private DateTime _session_high_set_et, _session_low_set_et;
        private readonly Dictionary<decimal, decimal> _session_volume_by_price = new Dictionary<decimal, decimal>();
        private readonly Dictionary<string, decimal> _opens_this_session = new Dictionary<string, decimal>();
        private decimal _vwap_price_volume, _vwap_volume;
        private bool _overnight_has_bars;
        private decimal _overnight_high, _overnight_low;
        private decimal _session_rth_close;
        private bool _has_prior_day;
        private decimal _prior_high, _prior_low, _prior_vah, _prior_val, _prior_poc, _prior_rth_close;

        private readonly Rolling_Profile _hour_profile = new Rolling_Profile { Period_Minutes = 60 };
        private readonly Rolling_Profile _quarter_profile = new Rolling_Profile { Period_Minutes = 15 };
        private readonly Rolling_Profile _four_hour_profile = new Rolling_Profile { Period_Minutes = 240 };

        // weekly (Globex week from Sunday 18:00 ET)
        private DateTime _week_key = DateTime.MinValue;
        private readonly Dictionary<decimal, decimal> _week_volume_by_price = new Dictionary<decimal, decimal>();
        private bool _has_prior_week;
        private decimal _prior_week_vah, _prior_week_val, _prior_week_poc;

        // baselines: average volume per price level over the last N bars, per session name
        private readonly Dictionary<string, Queue<decimal>> _level_average_history = new Dictionary<string, Queue<decimal>>();
        private readonly Dictionary<int, decimal> _last_push_band_aggression = new Dictionary<int, decimal>();

        // zones
        private int _next_zone_id = 1;
        private readonly List<Absorption_Zone> _zones = new List<Absorption_Zone>();
        private List<Level_Point> _current_levels = new List<Level_Point>();
        private readonly HashSet<string> _alerts_sent = new HashSet<string>();

        // log
        private bool _log_needs_header_rewrite = true;
        private string _log_status = "";

        #endregion

        public AbsorptionZones() : base(true)
        {
            DenyToChangePanel = true;
            EnableCustomDrawing = true;
            SubscribeToDrawingEvents(DrawingLayouts.Final);
            DataSeries[0].IsHidden = true;
        }

        protected override void OnRecalculate()
        {
            if (_keep_big_trades_on_recalculate) _keep_big_trades_on_recalculate = false;
            else
            {
                lock (_big_trade_lock) { _big_trades_by_bar.Clear(); _live_big_trades.Clear(); }
                _big_trades_requested = false;
            }

            _last_processed_bar = -1;
            _is_one_minute_chart = null;
            _session_key = DateTime.MinValue;
            _session_index = 0;
            Reset_Session_State();
            _has_prior_day = false;
            foreach (var profile in new[] { _hour_profile, _quarter_profile, _four_hour_profile })
            {
                profile.Key = DateTime.MinValue;
                profile.Volume_By_Price.Clear();
                profile.Completed.Clear();
                profile.Last_Completed_Mid = 0;
            }
            _week_key = DateTime.MinValue;
            _week_volume_by_price.Clear();
            _has_prior_week = false;
            _level_average_history.Clear();
            _last_push_band_aggression.Clear();
            _next_zone_id = 1;
            _zones.Clear();
            _current_levels = new List<Level_Point>();
            _log_needs_header_rewrite = true;
        }

        protected override void OnCalculate(int bar, decimal value)
        {
            var forming_candle = GetCandle(bar);
            _last_close = forming_candle.Close;
            if (_gex_timer == null && Gex_Mode == ZoneGexSourceMode.GexbotApi && _gex_status_a == "") Restart_Gex_Polling();

            if (_is_one_minute_chart == null && bar >= 3) _is_one_minute_chart = Check_One_Minute_Chart(bar);
            if (_is_one_minute_chart == false) return;

            int last_closed_bar = bar - 1; // the forming bar never creates or changes a zone
            while (_last_processed_bar < last_closed_bar)
            {
                _last_processed_bar++;
                Process_Closed_Bar(_last_processed_bar);
            }

            if (!_big_trades_requested && bar >= CurrentBar - 1 && CurrentBar > 2)
            {
                _big_trades_requested = true;
                try
                {
                    var last_time = GetCandle(CurrentBar - 1).Time;
                    int from_bar = Find_Bar_At_Time(last_time.AddDays(-Big_Trade_Days_To_Load));
                    RequestForCumulativeTrades(new CumulativeTradesRequest(GetCandle(Math.Max(0, from_bar)).Time));
                }
                catch { /* big trades unavailable: footprint rules still work */ }
            }
        }

        private bool Check_One_Minute_Chart(int bar)
        {
            TimeSpan smallest_gap = TimeSpan.MaxValue;
            int last = Math.Min(bar, 40);
            for (int k = 1; k <= last; k++)
            {
                var gap = GetCandle(k).Time - GetCandle(k - 1).Time;
                if (gap > TimeSpan.Zero && gap < smallest_gap) smallest_gap = gap;
            }
            return smallest_gap == TimeSpan.FromMinutes(1);
        }

        // =====================================================================
        #region Core

        private void Process_Closed_Bar(int bar_index)
        {
            var candle = GetCandle(bar_index);
            decimal tick_size = Tick_Size();
            DateTime bar_time_et = To_Eastern(candle.Time);

            Roll_Session_If_Needed(bar_time_et, bar_index, candle);
            Roll_Profile_If_Needed(_hour_profile, bar_time_et, Hourly_Profiles_To_Keep);
            Roll_Profile_If_Needed(_quarter_profile, bar_time_et, Quarter_Hour_Profiles_To_Keep);
            Roll_Profile_If_Needed(_four_hour_profile, bar_time_et, Four_Hour_Profiles_To_Keep);
            Roll_Week_If_Needed(bar_time_et);
            Capture_Opens(bar_time_et, candle);

            // levels are built from state BEFORE this bar, so this bar can test them
            _current_levels = Build_Levels(candle.Time, bar_time_et, tick_size);

            var footprint = Read_Footprint(candle);
            string session_name = Session_Name(bar_time_et);
            decimal level_average = Level_Average_For(session_name);

            // 1) advance existing zones with this bar
            foreach (var zone in _zones.ToList())
                Advance_Zone(zone, bar_index, candle, bar_time_et, tick_size);

            // 2) detect new prints on this bar
            if (bar_index > Push_Lookback_Bars + 5 && level_average > 0 && footprint.Count > 0)
            {
                var big_prints = Big_Trades_At(bar_index);
                foreach (int direction in new[] { 1, -1 })
                {
                    bool is_push = Is_Push_Bar(bar_index, candle, direction);
                    decimal band_aggression = Band_Aggression(footprint, candle, direction, tick_size);

                    Absorption_Zone candidate = null;
                    if (is_push && Detect_Absorption)
                        candidate = Try_Absorption(bar_index, candle, footprint, big_prints, direction, level_average, tick_size);
                    if (candidate == null && is_push && Detect_Exhaustion)
                        candidate = Try_Exhaustion(bar_index, candle, footprint, direction, level_average, band_aggression, tick_size);

                    if (candidate != null)
                    {
                        candidate.Formed_Et = bar_time_et;
                        candidate.Session_Name = session_name;
                        candidate.Session_Index = _session_index;
                        candidate.Level_Average = level_average;
                        Accept_Candidate(candidate, bar_index);
                    }
                    if (is_push) _last_push_band_aggression[direction] = band_aggression;
                }
            }

            // 3) fold this bar into baselines, profiles and session state
            Add_To_Level_Average(session_name, candle, footprint);
            Add_Bar_To_Profiles(candle, footprint);
            Update_Session_Extremes(candle, bar_time_et);
            Send_Alerts_For_Bar(bar_index);
        }

        private void Accept_Candidate(Absorption_Zone candidate, int bar_index)
        {
            Apply_Level_Filter(candidate);
            bool in_window = !Use_Trade_Windows || In_Trade_Window(candidate.Formed_Et);
            if (!candidate.Passed_Level_Filter || !in_window)
            {
                candidate.State = candidate.Passed_Level_Filter ? "outside_window" : "filtered";
                candidate.Zone_Id = _next_zone_id++;
                candidate.Final_Bar = bar_index;
                if (Log_Rejected_Candidates) Write_Zone_Row(candidate);
                return;
            }

            // merge with an overlapping print of the same kind from the previous bar
            var previous = _zones.LastOrDefault(z => z.Direction == candidate.Direction && z.Zone_Type == candidate.Zone_Type
                && z.Last_Candidate_Bar == bar_index - 1 && (z.State == "active" || z.State == "forming")
                && z.Zone_Bottom <= candidate.Zone_Top && candidate.Zone_Bottom <= z.Zone_Top);
            if (previous != null)
            {
                decimal new_bottom = Math.Min(previous.Zone_Bottom, candidate.Zone_Bottom);
                decimal new_top = Math.Max(previous.Zone_Top, candidate.Zone_Top);
                if (new_top - new_bottom > Max_Zone_Height_Points)
                {
                    if (candidate.Direction == 1) new_top = new_bottom + Max_Zone_Height_Points;
                    else new_bottom = new_top - Max_Zone_Height_Points;
                }
                previous.Zone_Bottom = new_bottom;
                previous.Zone_Top = new_top;
                previous.Bar_Low = Math.Min(previous.Bar_Low, candidate.Bar_Low);
                previous.Bar_High = Math.Max(previous.Bar_High, candidate.Bar_High);
                previous.Band_Volume += candidate.Band_Volume;
                previous.Band_Bid += candidate.Band_Bid;
                previous.Band_Ask += candidate.Band_Ask;
                previous.Band_Delta += candidate.Band_Delta;
                previous.Big_Trade_Contracts_In_Band += candidate.Big_Trade_Contracts_In_Band;
                previous.Heavy_Ratio = Math.Max(previous.Heavy_Ratio, candidate.Heavy_Ratio);
                previous.Last_Candidate_Bar = bar_index;
                foreach (var name in candidate.Value_Edge_Names) if (!previous.Value_Edge_Names.Contains(name)) previous.Value_Edge_Names.Add(name);
                foreach (var name in candidate.Key_Level_Names) if (!previous.Key_Level_Names.Contains(name)) previous.Key_Level_Names.Add(name);
                return;
            }

            candidate.Zone_Id = _next_zone_id++;
            candidate.Last_Candidate_Bar = bar_index;
            candidate.State = "forming";
            _zones.Add(candidate);
        }

        // ---------- detection ----------

        private bool Is_Push_Bar(int bar_index, IndicatorCandle candle, int direction)
        {
            decimal extreme = direction == 1 ? candle.Low : candle.High;
            bool new_extreme = true;
            for (int k = 1; k <= Push_Lookback_Bars && bar_index - k >= 0; k++)
            {
                var earlier = GetCandle(bar_index - k);
                if (direction == 1 && earlier.Low <= extreme) { new_extreme = false; break; }
                if (direction == -1 && earlier.High >= extreme) { new_extreme = false; break; }
            }
            if (new_extreme) return true;

            // or traded through a level from the far side
            decimal previous_close = GetCandle(bar_index - 1).Close;
            foreach (var level in _current_levels)
            {
                if (direction == 1 && previous_close > level.Price && candle.Low < level.Price) return true;
                if (direction == -1 && previous_close < level.Price && candle.High > level.Price) return true;
            }
            return false;
        }

        private static List<Footprint_Level> Band_Levels(List<Footprint_Level> footprint, IndicatorCandle candle, int direction, int band_ticks, decimal tick_size)
        {
            decimal span = (band_ticks - 1) * tick_size;
            return direction == 1
                ? footprint.Where(l => l.Price <= candle.Low + span).ToList()
                : footprint.Where(l => l.Price >= candle.High - span).ToList();
        }

        // aggressive volume into the extreme: bid (selling) at the low for longs, ask (buying) at the high for shorts
        private decimal Band_Aggression(List<Footprint_Level> footprint, IndicatorCandle candle, int direction, decimal tick_size)
        {
            var band = Band_Levels(footprint, candle, direction, Extreme_Band_Ticks, tick_size);
            return direction == 1 ? band.Sum(l => l.Bid) : band.Sum(l => l.Ask);
        }

        private Absorption_Zone Try_Absorption(int bar_index, IndicatorCandle candle, List<Footprint_Level> footprint,
            List<Big_Trade_Print> big_prints, int direction, decimal level_average, decimal tick_size)
        {
            var band = Band_Levels(footprint, candle, direction, Extreme_Band_Ticks, tick_size);
            if (band.Count == 0) return null;
            decimal band_bid = band.Sum(l => l.Bid), band_ask = band.Sum(l => l.Ask), band_volume = band.Sum(l => l.Volume);
            decimal band_aggression = direction == 1 ? band_bid : band_ask;
            decimal band_delta = band_ask - band_bid;
            decimal heavy_ratio = band_aggression / (level_average * Extreme_Band_Ticks);

            decimal band_span = (Extreme_Band_Ticks - 1) * tick_size;
            decimal big_in_band = big_prints
                .Where(p => p.Direction == -direction && (direction == 1 ? p.Price <= candle.Low + band_span : p.Price >= candle.High - band_span))
                .Sum(p => p.Volume);

            // 2) heavy aggression at the extreme (footprint or big trades)
            if (heavy_ratio < Absorption_Heavy_Multiplier && big_in_band <= 0) return null;
            // 3) the extreme side was the aggressor there
            if (band_volume <= 0 || -direction * band_delta < Absorption_Min_Band_Delta * band_volume) return null;

            // 4) no follow-through: close location now, or the next bar holds (checked on confirmation)
            decimal range = candle.High - candle.Low;
            decimal close_location = range > 0 ? (candle.Close - candle.Low) / range : 0.5m;
            decimal directional_close_location = direction == 1 ? close_location : 1 - close_location;

            // zone: the contiguous heavy cluster from the extreme
            decimal cluster_threshold = Cluster_Level_Multiplier * level_average;
            var ordered = direction == 1 ? footprint.OrderBy(l => l.Price).ToList() : footprint.OrderByDescending(l => l.Price).ToList();
            decimal extreme = direction == 1 ? candle.Low : candle.High;
            decimal cluster_edge = extreme;
            foreach (var level in ordered)
            {
                decimal aggression = direction == 1 ? level.Bid : level.Ask;
                if (aggression >= cluster_threshold) cluster_edge = level.Price;
                else break;
            }

            var zone = new Absorption_Zone
            {
                Zone_Type = "absorption",
                Direction = direction,
                Formed_Bar = bar_index,
                Bar_Low = candle.Low, Bar_High = candle.High, Bar_Close = candle.Close,
                Band_Volume = band_volume, Band_Bid = band_bid, Band_Ask = band_ask, Band_Delta = band_delta,
                Heavy_Ratio = heavy_ratio, Close_Location = close_location, Big_Trade_Contracts_In_Band = big_in_band,
                Needs_Next_Bar_Hold = directional_close_location < Absorption_Min_Close_Location
            };
            Set_Zone_Bounds(zone, extreme, cluster_edge, tick_size);
            return zone;
        }

        private Absorption_Zone Try_Exhaustion(int bar_index, IndicatorCandle candle, List<Footprint_Level> footprint,
            int direction, decimal level_average, decimal band_aggression, decimal tick_size)
        {
            // 1) a real push: at least 2 of the previous 4 bars also extended
            int extending_bars = 0;
            for (int k = 1; k <= 4 && bar_index - k - 1 >= 0; k++)
            {
                var bar_k = GetCandle(bar_index - k);
                var bar_before = GetCandle(bar_index - k - 1);
                if (direction == 1 ? bar_k.Low < bar_before.Low : bar_k.High > bar_before.High) extending_bars++;
            }
            if (extending_bars < 2) return null;

            // 2) thin extreme
            var low_levels = Band_Levels(footprint, candle, direction, Exhaustion_Low_Ticks, tick_size);
            decimal low_volume = low_levels.Sum(l => l.Volume);
            decimal low_volume_ratio = low_volume / (level_average * Exhaustion_Low_Ticks);
            if (low_volume_ratio > Exhaustion_Max_Low_Volume_Ratio) return null;

            // 3) fading aggression vs the previous push bar, or delta divergence
            decimal fade_percent = 0;
            bool faded = false;
            if (_last_push_band_aggression.TryGetValue(direction, out var previous_aggression) && previous_aggression > 0)
            {
                fade_percent = (previous_aggression - band_aggression) / previous_aggression * 100m;
                faded = fade_percent >= Exhaustion_Fade_Percent;
            }
            var previous_candle = GetCandle(bar_index - 1);
            bool delta_divergence = direction == 1
                ? candle.Low < previous_candle.Low && candle.Delta > previous_candle.Delta
                : candle.High > previous_candle.High && candle.Delta < previous_candle.Delta;
            if (!faded && !delta_divergence) return null;

            // zone: from the extreme to where volume returns
            decimal extreme = direction == 1 ? candle.Low : candle.High;
            var ordered = direction == 1 ? footprint.OrderBy(l => l.Price).ToList() : footprint.OrderByDescending(l => l.Price).ToList();
            decimal volume_returns_at = extreme;
            foreach (var level in ordered)
            {
                if (level.Price == extreme) continue;
                if (level.Volume >= 0.5m * level_average) { volume_returns_at = level.Price; break; }
            }

            var band = Band_Levels(footprint, candle, direction, Extreme_Band_Ticks, tick_size);
            decimal range = candle.High - candle.Low;
            var zone = new Absorption_Zone
            {
                Zone_Type = "exhaustion",
                Direction = direction,
                Formed_Bar = bar_index,
                Bar_Low = candle.Low, Bar_High = candle.High, Bar_Close = candle.Close,
                Band_Volume = band.Sum(l => l.Volume), Band_Bid = band.Sum(l => l.Bid), Band_Ask = band.Sum(l => l.Ask),
                Close_Location = range > 0 ? (candle.Close - candle.Low) / range : 0.5m,
                Low_Volume_Ratio = low_volume_ratio,
                Fade_Percent = fade_percent
            };
            zone.Band_Delta = zone.Band_Ask - zone.Band_Bid;
            Set_Zone_Bounds(zone, extreme, volume_returns_at, tick_size);
            return zone;
        }

        private void Set_Zone_Bounds(Absorption_Zone zone, decimal extreme, decimal inner_edge, decimal tick_size)
        {
            decimal min_height = Min_Zone_Height_Ticks * tick_size;
            decimal max_height = Math.Max(min_height, Max_Zone_Height_Points);
            decimal height = Math.Abs(inner_edge - extreme);
            if (height < min_height) height = min_height;
            if (height > max_height) height = max_height;
            if (zone.Direction == 1) { zone.Zone_Bottom = extreme; zone.Zone_Top = extreme + height; }
            else { zone.Zone_Top = extreme; zone.Zone_Bottom = extreme - height; }
        }

        // ---------- level filter ----------

        private static decimal Distance_To_Range(decimal price, decimal bottom, decimal top) =>
            price < bottom ? bottom - price : price > top ? price - top : 0m;

        private void Apply_Level_Filter(Absorption_Zone zone)
        {
            var edges = new List<(Level_Point level, decimal distance)>();
            var keys = new List<(Level_Point level, decimal distance)>();
            foreach (var level in _current_levels)
            {
                decimal distance = Distance_To_Range(level.Price, zone.Zone_Bottom, zone.Zone_Top);
                if (level.Is_Value_Edge)
                {
                    if (level.Edge_Side == 0 && !Include_POC) continue;
                    edges.Add((level, distance));
                }
                else keys.Add((level, distance));
            }

            bool Edge_Direction_Ok(Level_Point edge) =>
                !Require_Edge_Direction || edge.Edge_Side == 0 || edge.Edge_Side == -zone.Direction;

            var edges_ok = edges.Where(e => e.distance <= Level_Tolerance_Points && Edge_Direction_Ok(e.level)).OrderBy(e => e.distance).ToList();
            var keys_in_width = keys.Where(k => k.distance <= Confluence_Width_Points).OrderBy(k => k.distance).ToList();
            var keys_in_tolerance = keys.Where(k => k.distance <= Level_Tolerance_Points).OrderBy(k => k.distance).ToList();

            zone.Nearest_Edge_Distance = edges.Count > 0 ? edges.Min(e => e.distance) : -1;
            zone.Nearest_Key_Distance = keys.Count > 0 ? keys.Min(k => k.distance) : -1;

            // a second value edge from a different profile stacked on the first (e.g. Weekly VAH + Session VAH) counts as the confluence
            var stacked_edges = new List<(Level_Point level, decimal distance)>();
            if (Count_Stacked_Value_Edges && edges_ok.Count > 0)
            {
                var anchor_edge = edges_ok[0].level;
                stacked_edges = edges_ok.Where(e => e.level.Source != anchor_edge.Source && Math.Abs(e.level.Price - anchor_edge.Price) <= Stack_Tolerance_Points).ToList();
            }
            zone.Passed_Strict_Filter = edges_ok.Count > 0 && (keys_in_width.Count > 0 || stacked_edges.Count > 0);

            switch (Level_Filter_Mode)
            {
                case ZoneLevelFilterMode.KeyLevelPlusValueEdge:
                    zone.Passed_Level_Filter = zone.Passed_Strict_Filter;
                    zone.Value_Edge_Names = edges_ok.Select(e => e.level.Name).Distinct().ToList();
                    zone.Key_Level_Names = keys_in_width.Select(k => k.level.Name).ToList();
                    break;
                case ZoneLevelFilterMode.AnyKeyLevel:
                    zone.Passed_Level_Filter = edges_ok.Count > 0 || keys_in_tolerance.Count > 0;
                    zone.Value_Edge_Names = edges_ok.Select(e => e.level.Name).ToList();
                    zone.Key_Level_Names = keys_in_tolerance.Select(k => k.level.Name).ToList();
                    break;
                default:
                    zone.Passed_Level_Filter = true;
                    zone.Value_Edge_Names = edges_ok.Select(e => e.level.Name).ToList();
                    zone.Key_Level_Names = keys_in_width.Select(k => k.level.Name).ToList();
                    break;
            }

            // value context against the prior day value area
            if (_has_prior_day)
            {
                if (zone.Direction == 1)
                    zone.Value_Context = zone.Zone_Top < _prior_val ? "into" : zone.Zone_Bottom > _prior_vah ? "away" : "inside";
                else
                    zone.Value_Context = zone.Zone_Bottom > _prior_vah ? "into" : zone.Zone_Top < _prior_val ? "away" : "inside";
            }
        }

        // ---------- zone life (observation only) ----------

        private static decimal Minutes_Between(DateTime from_et, DateTime to_et) => (decimal)(to_et - from_et).TotalMinutes;

        private void Advance_Zone(Absorption_Zone zone, int bar_index, IndicatorCandle candle, DateTime bar_time_et, decimal tick_size)
        {
            if (zone.Is_Final) return;
            int d = zone.Direction;
            decimal extreme = d == 1 ? zone.Bar_Low : zone.Bar_High;

            if (zone.State == "forming")
            {
                if (bar_index <= zone.Last_Candidate_Bar) return;
                bool confirmed;
                if (zone.Zone_Type == "absorption")
                {
                    bool closed_through = d == 1 ? candle.Close < zone.Zone_Bottom - tick_size : candle.Close > zone.Zone_Top + tick_size;
                    if (zone.Needs_Next_Bar_Hold)
                    {
                        bool limited_follow_through = d == 1 ? candle.Low >= extreme - Follow_Through_Ticks * tick_size
                                                             : candle.High <= extreme + Follow_Through_Ticks * tick_size;
                        bool closed_back = d == 1 ? candle.Close > extreme : candle.Close < extreme;
                        confirmed = limited_follow_through && closed_back;
                    }
                    else confirmed = !closed_through;
                }
                else
                {
                    bool held = d == 1 ? candle.Low >= extreme - tick_size : candle.High <= extreme + tick_size;
                    bool closed_past = d == 1 ? candle.Close > zone.Bar_Close : candle.Close < zone.Bar_Close;
                    confirmed = held && closed_past;
                }

                if (!confirmed) { Finish_Zone(zone, "rejected", bar_index); return; }
                zone.State = "active";
                zone.Confirmed_Bar = bar_index;
                zone.Confirmed_Et = bar_time_et;
                zone.Confirm_Close = candle.Close;
                zone.Was_Away = d == 1 ? candle.Low > zone.Zone_Top : candle.High < zone.Zone_Bottom;
                return;
            }

            // active: watch how price treats the zone
            if (bar_index <= zone.Confirmed_Bar) return;
            decimal minutes = Minutes_Between(zone.Confirmed_Et, bar_time_et) + 1m;
            decimal away = d == 1 ? candle.High - zone.Confirm_Close : zone.Confirm_Close - candle.Low;
            decimal through = d == 1 ? zone.Confirm_Close - candle.Low : candle.High - zone.Confirm_Close;
            zone.Move_Away = Math.Max(zone.Move_Away, away);
            zone.Move_Through = Math.Max(zone.Move_Through, through);
            if (!zone.Snapshot_30_Done) { zone.Move_Away_30 = zone.Move_Away; zone.Move_Through_30 = zone.Move_Through; if (minutes >= 30) zone.Snapshot_30_Done = true; }
            if (!zone.Snapshot_60_Done) { zone.Move_Away_60 = zone.Move_Away; zone.Move_Through_60 = zone.Move_Through; if (minutes >= 60) zone.Snapshot_60_Done = true; }
            zone.Minutes_Active = minutes;

            bool closed_through_zone = d == 1 ? candle.Close < zone.Zone_Bottom - Break_Ticks * tick_size
                                              : candle.Close > zone.Zone_Top + Break_Ticks * tick_size;
            if (closed_through_zone) { Finish_Zone(zone, "broken", bar_index); return; }

            bool touched_zone = d == 1 ? candle.Low <= zone.Zone_Top : candle.High >= zone.Zone_Bottom;
            if (touched_zone && zone.Was_Away)
            {
                zone.Retests++;
                bool held = d == 1 ? candle.Close > zone.Zone_Top : candle.Close < zone.Zone_Bottom;
                if (held) zone.Holds++;
            }
            zone.Was_Away = d == 1 ? candle.Low > zone.Zone_Top : candle.High < zone.Zone_Bottom;

            if (Zone_Life_Minutes > 0 && minutes >= Zone_Life_Minutes) Finish_Zone(zone, "expired", bar_index);
        }

        private void Finish_Zone(Absorption_Zone zone, string final_state, int bar_index)
        {
            zone.State = final_state;
            zone.Final_Bar = bar_index;
            Write_Zone_Row(zone);
        }

        private void Close_Open_Zones_On_Roll(int bar_index)
        {
            foreach (var zone in _zones.Where(z => !z.Is_Final).ToList())
                Finish_Zone(zone, zone.State == "forming" ? "rejected" : "expired", Math.Max(0, bar_index - 1));
        }

        private void Send_Alerts_For_Bar(int bar_index)
        {
            if (CurrentBar <= 0 || bar_index < CurrentBar - 3) return; // history replay never alerts
            foreach (var zone in _zones)
            {
                string kind = zone.Zone_Type == "absorption" ? "Absorption" : "Exhaustion";
                if (Alert_On_Confirmed && zone.Confirmed_Bar == bar_index)
                    Try_Alert($"conf-{zone.Zone_Id}", $"{kind}: {zone.Side_Text} at {Levels_Text(zone, 2)} {Price_Text(zone.Zone_Bottom)}-{Price_Text(zone.Zone_Top)}");
                if (Alert_On_Broken && zone.State == "broken" && zone.Final_Bar == bar_index)
                    Try_Alert($"brk-{zone.Zone_Id}", $"{kind} zone broken: {Price_Text(zone.Zone_Bottom)}-{Price_Text(zone.Zone_Top)}");
            }
        }

        private void Try_Alert(string key, string message)
        {
            if (!_alerts_sent.Add(key)) return;
            try { AddAlert(Alert_Sound_File, message); } catch { }
        }

        private static string Levels_Text(Absorption_Zone zone, int max_names)
        {
            var names = zone.Value_Edge_Names.Concat(zone.Key_Level_Names).Distinct().Take(max_names).ToList();
            return names.Count > 0 ? string.Join(" + ", names) : "no level";
        }

        #endregion

        #region Levels and profiles

        private void Reset_Session_State()
        {
            _session_has_bars = false;
            _session_high = 0; _session_low = 0;
            _session_volume_by_price.Clear();
            _opens_this_session.Clear();
            _vwap_price_volume = 0; _vwap_volume = 0;
            _overnight_has_bars = false;
            _overnight_high = 0; _overnight_low = 0;
            _session_rth_close = 0;
        }

        private void Roll_Session_If_Needed(DateTime bar_time_et, int bar_index, IndicatorCandle candle)
        {
            // a Globex day starts at 18:00 ET: shifting by +6h makes it one calendar date
            DateTime session_key = bar_time_et.AddHours(6).Date;
            if (session_key == _session_key) return;

            if (_session_key != DateTime.MinValue)
            {
                Close_Open_Zones_On_Roll(bar_index);
                if (_session_has_bars)
                {
                    var (vah, val, poc) = Value_Area(_session_volume_by_price);
                    _prior_high = _session_high; _prior_low = _session_low;
                    _prior_vah = vah; _prior_val = val; _prior_poc = poc;
                    _prior_rth_close = _session_rth_close;
                    _has_prior_day = poc > 0;
                }
                _session_index++;
            }
            _session_key = session_key;
            _session_start_bar = bar_index;
            Reset_Session_State();
            _hour_profile.Completed.Clear();
            _quarter_profile.Completed.Clear();
        }

        private void Roll_Profile_If_Needed(Rolling_Profile profile, DateTime bar_time_et, int keep)
        {
            // buckets anchored at the 18:00 ET Globex open (15m, 1h and 4h blocks all line up with it)
            DateTime globex_anchor = bar_time_et.AddHours(6).Date.AddHours(-6);
            int bucket = (int)((bar_time_et - globex_anchor).TotalMinutes / profile.Period_Minutes);
            DateTime key = globex_anchor.AddMinutes(bucket * profile.Period_Minutes);
            if (key == profile.Key) return;
            if (profile.Key != DateTime.MinValue && profile.Volume_By_Price.Count > 0)
            {
                var (vah, val, poc) = Value_Area(profile.Volume_By_Price);
                if (poc > 0)
                {
                    profile.Completed.Add((profile.Key.ToString("HH:mm", CultureInfo.InvariantCulture), vah, val, poc));
                    while (profile.Completed.Count > keep) profile.Completed.RemoveAt(0);
                    profile.Last_Completed_Mid = (profile.High + profile.Low) / 2m;
                }
            }
            profile.Key = key;
            profile.Volume_By_Price.Clear();
            profile.High = 0; profile.Low = 0;
        }

        private void Roll_Week_If_Needed(DateTime bar_time_et)
        {
            // Globex week starts Sunday 18:00 ET: after +6h that is Monday 00:00
            DateTime shifted = bar_time_et.AddHours(6).Date;
            int days_since_monday = ((int)shifted.DayOfWeek + 6) % 7;
            DateTime week_key = shifted.AddDays(-days_since_monday);
            if (week_key == _week_key) return;
            if (_week_key != DateTime.MinValue && _week_volume_by_price.Count > 0)
            {
                var (vah, val, poc) = Value_Area(_week_volume_by_price);
                _prior_week_vah = vah; _prior_week_val = val; _prior_week_poc = poc;
                _has_prior_week = poc > 0;
            }
            _week_key = week_key;
            _week_volume_by_price.Clear();
        }

        private void Capture_Opens(DateTime bar_time_et, IndicatorCandle candle)
        {
            void Capture(bool enabled, string name, int hour, int minute)
            {
                if (!enabled || _opens_this_session.ContainsKey(name)) return;
                var open_time = new DateTime(bar_time_et.Year, bar_time_et.Month, bar_time_et.Day, hour, minute, 0);
                if (hour >= 18) open_time = open_time.AddDays(bar_time_et.Hour >= 18 ? 0 : -1);
                if (bar_time_et >= open_time && bar_time_et < open_time.AddMinutes(30)) _opens_this_session[name] = candle.Open;
            }
            Capture(Open_Globex, "Globex open", 18, 0);
            Capture(Open_Asia, "20:00 open", 20, 0);
            Capture(Open_True_Day, "True day open", 0, 0);
            Capture(Open_0830, "8:30 open", 8, 30);
            Capture(Open_Rth, "RTH open", 9, 30);
            Capture(Open_1000, "10:00 open", 10, 0);
        }

        private void Update_Session_Extremes(IndicatorCandle candle, DateTime bar_time_et)
        {
            if (!_session_has_bars)
            {
                _session_high = candle.High; _session_low = candle.Low;
                _session_high_set_et = _session_low_set_et = bar_time_et;
                _session_has_bars = true;
            }
            else
            {
                if (candle.High > _session_high) { _session_high = candle.High; _session_high_set_et = bar_time_et; }
                if (candle.Low < _session_low) { _session_low = candle.Low; _session_low_set_et = bar_time_et; }
            }

            decimal typical = (candle.High + candle.Low + candle.Close) / 3m;
            _vwap_price_volume += typical * candle.Volume;
            _vwap_volume += candle.Volume;

            var time_of_day = bar_time_et.TimeOfDay;
            bool is_rth = time_of_day >= new TimeSpan(9, 30, 0) && time_of_day < new TimeSpan(16, 0, 0);
            bool is_overnight = time_of_day >= new TimeSpan(18, 0, 0) || time_of_day < new TimeSpan(9, 30, 0);
            if (is_rth) _session_rth_close = candle.Close;
            if (is_overnight)
            {
                if (!_overnight_has_bars) { _overnight_high = candle.High; _overnight_low = candle.Low; _overnight_has_bars = true; }
                else { _overnight_high = Math.Max(_overnight_high, candle.High); _overnight_low = Math.Min(_overnight_low, candle.Low); }
            }
        }

        private List<Footprint_Level> Read_Footprint(IndicatorCandle candle)
        {
            var levels = new List<Footprint_Level>();
            try
            {
                foreach (var price_level in candle.GetAllPriceLevels())
                    levels.Add(new Footprint_Level { Price = price_level.Price, Bid = price_level.Bid, Ask = price_level.Ask, Volume = price_level.Volume });
            }
            catch { }
            return levels;
        }

        private void Add_To_Level_Average(string session_name, IndicatorCandle candle, List<Footprint_Level> footprint)
        {
            int level_count = footprint.Count > 0 ? footprint.Count : Math.Max(1, (int)((candle.High - candle.Low) / Tick_Size()) + 1);
            decimal volume_per_level = candle.Volume / level_count;
            if (!_level_average_history.TryGetValue(session_name, out var history))
                _level_average_history[session_name] = history = new Queue<decimal>();
            history.Enqueue(volume_per_level);
            while (history.Count > Baseline_Bars) history.Dequeue();
        }

        private decimal Level_Average_For(string session_name)
        {
            if (!_level_average_history.TryGetValue(session_name, out var history) || history.Count < Math.Min(10, Baseline_Bars)) return 0;
            return history.Average();
        }

        private void Add_Bar_To_Profiles(IndicatorCandle candle, List<Footprint_Level> footprint)
        {
            void Add(Dictionary<decimal, decimal> map, decimal price, decimal volume)
            {
                map.TryGetValue(price, out var existing);
                map[price] = existing + volume;
            }
            var maps = new[] { _session_volume_by_price, _hour_profile.Volume_By_Price, _quarter_profile.Volume_By_Price, _four_hour_profile.Volume_By_Price, _week_volume_by_price };
            if (footprint.Count > 0)
            {
                foreach (var level in footprint)
                    foreach (var map in maps) Add(map, level.Price, level.Volume);
            }
            else
                foreach (var map in maps) Add(map, candle.Close, candle.Volume);

            foreach (var profile in new[] { _hour_profile, _quarter_profile, _four_hour_profile })
            {
                if (profile.High == 0 && profile.Low == 0) { profile.High = candle.High; profile.Low = candle.Low; }
                else { profile.High = Math.Max(profile.High, candle.High); profile.Low = Math.Min(profile.Low, candle.Low); }
            }
        }

        private (decimal vah, decimal val, decimal poc) Value_Area(Dictionary<decimal, decimal> volume_by_price)
        {
            if (volume_by_price.Count == 0) return (0, 0, 0);
            var prices = volume_by_price.Keys.OrderBy(p => p).ToList();
            decimal total_volume = volume_by_price.Values.Sum();
            int poc_index = 0;
            for (int k = 1; k < prices.Count; k++)
                if (volume_by_price[prices[k]] > volume_by_price[prices[poc_index]]) poc_index = k;

            decimal target_volume = total_volume * Value_Area_Percent / 100m;
            decimal included_volume = volume_by_price[prices[poc_index]];
            int low_index = poc_index, high_index = poc_index;
            while (included_volume < target_volume && (low_index > 0 || high_index < prices.Count - 1))
            {
                decimal volume_above = high_index < prices.Count - 1 ? volume_by_price[prices[high_index + 1]] : -1;
                decimal volume_below = low_index > 0 ? volume_by_price[prices[low_index - 1]] : -1;
                if (volume_above >= volume_below) { high_index++; included_volume += volume_above; }
                else { low_index--; included_volume += volume_below; }
            }
            return (prices[high_index], prices[low_index], prices[poc_index]);
        }

        private List<Level_Point> Build_Levels(DateTime bar_time_utc, DateTime bar_time_et, decimal tick_size)
        {
            var levels = new List<Level_Point>();
            void Value(string source, decimal vah, decimal val, decimal poc)
            {
                void Add(string kind, decimal price, int side)
                {
                    if (price > 0) levels.Add(new Level_Point { Name = $"{source} {kind}", Source = source, Is_Value_Edge = true, Edge_Side = side, Price = Round_To_Tick(price, tick_size) });
                }
                Add("VAH", vah, 1); Add("VAL", val, -1); Add("POC", poc, 0);
            }
            void Key(string name, decimal price)
            {
                if (price > 0) levels.Add(new Level_Point { Name = name, Source = name, Is_Value_Edge = false, Edge_Side = 0, Price = Round_To_Tick(price, tick_size) });
            }

            // value edges
            if (Use_Weekly_Value && _week_volume_by_price.Count > 0)
            {
                var (vah, val, poc) = Value_Area(_week_volume_by_price);
                Value("Weekly", vah, val, poc);
            }
            if (Use_Prior_Week_Value && _has_prior_week) Value("Prior week", _prior_week_vah, _prior_week_val, _prior_week_poc);
            if (Use_Session_Value && _session_volume_by_price.Count > 0)
            {
                var (vah, val, poc) = Value_Area(_session_volume_by_price);
                Value("Session", vah, val, poc);
            }
            if (Use_Prior_Day_Value && _has_prior_day) Value("Prior day", _prior_vah, _prior_val, _prior_poc);
            if (Use_4h_Profiles)
                foreach (var block in _four_hour_profile.Completed) Value($"4H {block.label}", block.vah, block.val, block.poc);
            if (Use_Hourly_Profiles)
                foreach (var hour in _hour_profile.Completed) Value($"1H {hour.label}", hour.vah, hour.val, hour.poc);
            if (Use_15m_Profiles)
                foreach (var quarter in _quarter_profile.Completed) Value($"15m {quarter.label}", quarter.vah, quarter.val, quarter.poc);
            if (Use_4h_Mid && _four_hour_profile.Last_Completed_Mid > 0) Key("4H mid", _four_hour_profile.Last_Completed_Mid);

            // key levels
            foreach (var open in _opens_this_session) Key(open.Key, open.Value);
            if (Use_Session_High_Low && _session_has_bars)
            {
                if ((bar_time_et - _session_high_set_et).TotalMinutes >= 15) Key("Session high", _session_high);
                if ((bar_time_et - _session_low_set_et).TotalMinutes >= 15) Key("Session low", _session_low);
            }
            if (Use_Prior_Day_Levels && _has_prior_day)
            {
                Key("Prior day high", _prior_high); Key("Prior day low", _prior_low); Key("Prior RTH close", _prior_rth_close);
            }
            if (Use_Overnight_High_Low && _overnight_has_bars && bar_time_et.TimeOfDay >= new TimeSpan(9, 30, 0) && bar_time_et.TimeOfDay < new TimeSpan(18, 0, 0))
            {
                Key("Overnight high", _overnight_high); Key("Overnight low", _overnight_low);
            }
            if (Use_Vwap && _vwap_volume > 0) Key("VWAP", _vwap_price_volume / _vwap_volume);
            Key("Manual 1", Manual_Level_1); Key("Manual 2", Manual_Level_2); Key("Manual 3", Manual_Level_3); Key("Manual 4", Manual_Level_4);
            Key("Call wall", Manual_Call_Wall); Key("Put wall", Manual_Put_Wall); Key("Gamma flip", Manual_Gamma_Flip);
            foreach (var gex_level in Gex_Levels_For(bar_time_utc)) Key(gex_level.name, gex_level.price);
            return levels;
        }

        #endregion
        #region Time helpers

        private decimal Tick_Size() => InstrumentInfo?.TickSize > 0 ? InstrumentInfo.TickSize : 0.25m;

        private DateTime To_Eastern(DateTime bar_time_utc)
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
                try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(bar_time_utc, DateTimeKind.Utc), _eastern_zone); }
                catch { }
            }
            return bar_time_utc.AddHours(Fallback_Utc_Offset_Hours);
        }

        private bool In_Trade_Window(DateTime time_et)
        {
            int now = time_et.Hour * 100 + time_et.Minute;
            bool Inside(bool on, int start, int end) =>
                on && (start <= end ? now >= start && now < end : now >= start || now < end); // handles windows across midnight
            return Inside(Asia_Window_On, Asia_Window_Start, Asia_Window_End)
                || Inside(New_York_Window_On, New_York_Window_Start, New_York_Window_End)
                || Inside(London_Window_On, London_Window_Start, London_Window_End);
        }

        private static string Session_Name(DateTime time_et)
        {
            int hour = time_et.Hour;
            if (hour >= 18 || hour < 2) return "Asia";
            if (hour < 8) return "London";
            return "New York";
        }

        private int Big_Trade_Size_For(DateTime time_et)
        {
            string session = Session_Name(time_et);
            return session == "Asia" ? Big_Trade_Size_Asia : session == "London" ? Big_Trade_Size_London : Big_Trade_Size_New_York;
        }

        private static decimal Round_To_Tick(decimal price, decimal tick_size) => tick_size > 0 ? Math.Round(price / tick_size) * tick_size : price;
        private static string Price_Text(decimal price) => price.ToString("0.##", CultureInfo.InvariantCulture);
        private static string Money_Text(decimal dollars) => (dollars < 0 ? "-$" : "$") + Math.Abs(dollars).ToString("0", CultureInfo.InvariantCulture);

        #endregion
        #region Big trades feed

        private readonly object _big_trade_lock = new object();
        private readonly Dictionary<int, List<Big_Trade_Print>> _big_trades_by_bar = new Dictionary<int, List<Big_Trade_Print>>();
        private readonly Dictionary<CumulativeTrade, (int bar, Big_Trade_Print print)> _live_big_trades = new Dictionary<CumulativeTrade, (int, Big_Trade_Print)>();
        private bool _big_trades_requested, _keep_big_trades_on_recalculate, _big_trades_loaded;

        private int Find_Bar_At_Time(DateTime time)
        {
            int low = 0, high = CurrentBar - 1, answer = 0;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (GetCandle(middle).Time <= time) { answer = middle; low = middle + 1; } else high = middle - 1;
            }
            return answer;
        }

        private static Big_Trade_Print To_Print(CumulativeTrade trade) => new Big_Trade_Print
        {
            Volume = trade.Volume,
            Direction = trade.Direction == TradeDirection.Buy ? 1 : trade.Direction == TradeDirection.Sell ? -1 : 0,
            Price = trade.Direction == TradeDirection.Sell ? Math.Min(trade.FirstPrice, trade.Lastprice) : Math.Max(trade.FirstPrice, trade.Lastprice)
        };

        private bool Is_Big(CumulativeTrade trade) =>
            trade.Direction != TradeDirection.Between && trade.Volume >= Big_Trade_Size_For(To_Eastern(trade.Time));

        private void Store_Print(int bar, Big_Trade_Print print)
        {
            if (!_big_trades_by_bar.TryGetValue(bar, out var list)) _big_trades_by_bar[bar] = list = new List<Big_Trade_Print>();
            list.Add(print);
        }

        protected override void OnCumulativeTradesResponse(CumulativeTradesRequest request, IEnumerable<CumulativeTrade> cumulativeTrades)
        {
            try
            {
                lock (_big_trade_lock)
                {
                    _big_trades_by_bar.Clear();
                    foreach (var trade in cumulativeTrades)
                        if (Is_Big(trade)) Store_Print(Find_Bar_At_Time(trade.Time), To_Print(trade));
                }
                _big_trades_loaded = true;
                _keep_big_trades_on_recalculate = true;
                RecalculateValues();
            }
            catch { }
        }

        protected override void OnCumulativeTrade(CumulativeTrade trade) => Live_Big_Trade(trade);
        protected override void OnUpdateCumulativeTrade(CumulativeTrade trade) => Live_Big_Trade(trade);

        private void Live_Big_Trade(CumulativeTrade trade)
        {
            if (!Is_Big(trade)) return;
            lock (_big_trade_lock)
            {
                var print = To_Print(trade);
                if (_live_big_trades.TryGetValue(trade, out var known)) { known.print.Volume = print.Volume; known.print.Price = print.Price; return; }
                int bar = Find_Bar_At_Time(trade.Time);
                Store_Print(bar, print);
                _live_big_trades[trade] = (bar, print);
                if (_live_big_trades.Count > 5000) _live_big_trades.Clear();
            }
        }

        private List<Big_Trade_Print> Big_Trades_At(int bar)
        {
            lock (_big_trade_lock) return _big_trades_by_bar.TryGetValue(bar, out var list) ? list.ToList() : new List<Big_Trade_Print>();
        }

        #endregion
        #region Gexbot feed (optional; same endpoint as Acceptance vs Denial)

        private static readonly HttpClient Gex_Http = Create_Gex_Http();
        private static HttpClient Create_Gex_Http()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AbsorptionZones/1.0");
            return client;
        }

        private class Gex_Snapshot
        {
            public decimal Zero_Gamma, Call_Wall, Put_Wall, Spot;
            public DateTime Received_Utc = DateTime.MinValue;
            public DateTime First_Live_Utc = DateTime.MinValue;
        }

        private readonly object _gex_lock = new object();
        private Timer _gex_timer;
        private int _gex_busy;
        private readonly Gex_Snapshot _gex_a = new Gex_Snapshot(), _gex_b = new Gex_Snapshot();
        private string _gex_status_a = "", _gex_status_b = "";

        private void Restart_Gex_Polling()
        {
            _gex_timer?.Dispose();
            _gex_timer = null;
            lock (_gex_lock)
            {
                foreach (var snapshot in new[] { _gex_a, _gex_b })
                {
                    snapshot.Zero_Gamma = snapshot.Call_Wall = snapshot.Put_Wall = snapshot.Spot = 0;
                    snapshot.Received_Utc = DateTime.MinValue;
                    snapshot.First_Live_Utc = DateTime.MinValue;
                }
            }
            if (Gex_Mode != ZoneGexSourceMode.GexbotApi) { _gex_status_a = "manual"; _gex_status_b = ""; return; }
            if (string.IsNullOrWhiteSpace(Gex_Api_Key)) { _gex_status_a = "enter your Gexbot API key (settings 03b)"; _gex_status_b = ""; return; }
            _gex_status_a = "connecting…";
            _gex_status_b = Gex_Use_Ticker_B ? "connecting…" : "";
            _gex_timer = new Timer(_ => { _ = Poll_Gex_Async(); }, null, TimeSpan.Zero, TimeSpan.FromSeconds(Math.Max(5, Gex_Refresh_Seconds)));
        }

        private async Task Poll_Gex_Async()
        {
            if (Interlocked.Exchange(ref _gex_busy, 1) == 1) return;
            try
            {
                _gex_status_a = await Fetch_Gex_Async(Gex_Ticker_A, _gex_a).ConfigureAwait(false);
                if (Gex_Use_Ticker_B && !string.IsNullOrWhiteSpace(Gex_Ticker_B))
                    _gex_status_b = await Fetch_Gex_Async(Gex_Ticker_B, _gex_b).ConfigureAwait(false);
            }
            finally { Interlocked.Exchange(ref _gex_busy, 0); }
        }

        private async Task<string> Fetch_Gex_Async(string ticker, Gex_Snapshot snapshot)
        {
            try
            {
                string period = Gex_Expiry == ZoneGexExpiryChoice.Full ? "full" : Gex_Expiry == ZoneGexExpiryChoice.NextExpiry ? "one" : "zero";
                var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.gexbot.com/{ticker}/classic/{period}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Gex_Api_Key);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await Gex_Http.SendAsync(request).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return $"HTTP {(int)response.StatusCode}";

                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                decimal Number(params string[] names)
                {
                    foreach (var name in names)
                        if (root.TryGetProperty(name, out var element))
                        {
                            if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var number)) return number;
                            if (element.ValueKind == JsonValueKind.String && decimal.TryParse(element.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)) return parsed;
                        }
                    return 0;
                }
                lock (_gex_lock)
                {
                    snapshot.Zero_Gamma = Number("zero_gamma");
                    snapshot.Call_Wall = Number("major_pos_vol");
                    snapshot.Put_Wall = Number("major_neg_vol");
                    snapshot.Spot = Number("spot", "price", "last");
                    snapshot.Received_Utc = DateTime.UtcNow;
                    if (snapshot.First_Live_Utc == DateTime.MinValue && snapshot.Zero_Gamma > 0) snapshot.First_Live_Utc = DateTime.UtcNow;
                }
                return snapshot.Zero_Gamma > 0 ? "ok" : "connected, no zero gamma";
            }
            catch (Exception error) { return "error: " + error.GetType().Name; }
        }

        private decimal Ratio_To_Chart(Gex_Snapshot snapshot)
        {
            decimal spot = snapshot.Spot, close = _last_close;
            if (spot <= 0 || close <= 0) return 1m;
            decimal ratio = close / spot;
            return Math.Abs(ratio - 1m) < 0.01m ? 1m : ratio;
        }

        private bool Is_Live_For(Gex_Snapshot snapshot, DateTime bar_time_utc) =>
            Gex_Mode == ZoneGexSourceMode.GexbotApi && snapshot.Zero_Gamma > 0
            && DateTime.UtcNow - snapshot.Received_Utc < TimeSpan.FromMinutes(10)
            && bar_time_utc >= snapshot.First_Live_Utc.AddMinutes(-1);

        private List<(string name, decimal price)> Gex_Levels_For(DateTime bar_time_utc)
        {
            var levels = new List<(string, decimal)>();
            if (Gex_Mode != ZoneGexSourceMode.GexbotApi) return levels;
            lock (_gex_lock)
            {
                void Add_Source(string prefix, Gex_Snapshot snapshot)
                {
                    if (!Is_Live_For(snapshot, bar_time_utc)) return;
                    decimal ratio = Ratio_To_Chart(snapshot);
                    if (snapshot.Call_Wall > 0) levels.Add((prefix + " call wall", snapshot.Call_Wall * ratio));
                    if (snapshot.Put_Wall > 0) levels.Add((prefix + " put wall", snapshot.Put_Wall * ratio));
                    levels.Add((prefix + " gamma flip", snapshot.Zero_Gamma * ratio));
                }
                Add_Source(Short_Ticker(Gex_Ticker_A), _gex_a);
                if (Gex_Use_Ticker_B) Add_Source(Short_Ticker(Gex_Ticker_B), _gex_b);
            }
            return levels;
        }

        private static string Short_Ticker(string ticker) => (ticker ?? "").Replace("NQ_NDX", "NDX").Replace("ES_SPX", "SPX");

        protected override void OnDispose()
        {
            _gex_timer?.Dispose();
            _gex_timer = null;
            base.OnDispose();
        }

        #endregion
        // =====================================================================
        #region Zone log

        private const string Zone_Log_Header =
            "zone_id,formed_et,session,type,side,bar_low,bar_high,zone_bottom,zone_top,zone_height_pts,"
          + "band_volume,band_bid,band_ask,band_delta,level_average,heavy_ratio,close_location,big_trade_contracts_in_band,"
          + "low_volume_ratio,fade_pct,passed_level_filter,value_edges,key_levels,nearest_edge_distance_pts,nearest_key_distance_pts,"
          + "value_context,state_final,confirmed_et,confirm_close,minutes_active,retests,holds,"
          + "move_away_30m,move_through_30m,move_away_60m,move_through_60m";

        private string Zone_Log_Path()
        {
            string folder = string.IsNullOrWhiteSpace(Zone_Log_Folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AbsorptionZones")
                : Zone_Log_Folder;
            Directory.CreateDirectory(folder);
            string instrument = "chart";
            try { if (!string.IsNullOrWhiteSpace(InstrumentInfo?.Instrument)) instrument = InstrumentInfo.Instrument; } catch { }
            foreach (char bad in Path.GetInvalidFileNameChars()) instrument = instrument.Replace(bad, '_');
            return Path.Combine(folder, $"zones_{instrument}.csv");
        }

        private void Write_Zone_Row(Absorption_Zone zone)
        {
            if (!Write_Zone_Log || zone.Logged) return;
            zone.Logged = true;
            try
            {
                string F(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
                string Optional(decimal value) => value < 0 ? "" : F(value);
                string Time(DateTime time) => time == DateTime.MinValue ? "" : time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                string Quote(string text) => "\"" + (text ?? "").Replace("\"", "'") + "\"";
                bool was_confirmed = zone.Confirmed_Bar >= 0;

                var row = new StringBuilder();
                row.Append(zone.Zone_Id).Append(',')
                   .Append(Time(zone.Formed_Et)).Append(',')
                   .Append(zone.Session_Name).Append(',')
                   .Append(zone.Zone_Type).Append(',')
                   .Append(zone.Side_Text.Replace(' ', '_')).Append(',')
                   .Append(F(zone.Bar_Low)).Append(',').Append(F(zone.Bar_High)).Append(',')
                   .Append(F(zone.Zone_Bottom)).Append(',').Append(F(zone.Zone_Top)).Append(',')
                   .Append(F(zone.Zone_Top - zone.Zone_Bottom)).Append(',')
                   .Append(F(zone.Band_Volume)).Append(',').Append(F(zone.Band_Bid)).Append(',').Append(F(zone.Band_Ask)).Append(',')
                   .Append(F(zone.Band_Delta)).Append(',').Append(F(zone.Level_Average)).Append(',')
                   .Append(F(zone.Heavy_Ratio)).Append(',').Append(F(zone.Close_Location)).Append(',')
                   .Append(F(zone.Big_Trade_Contracts_In_Band)).Append(',')
                   .Append(zone.Zone_Type == "exhaustion" ? F(zone.Low_Volume_Ratio) : "").Append(',')
                   .Append(zone.Zone_Type == "exhaustion" ? F(zone.Fade_Percent) : "").Append(',')
                   .Append(zone.Passed_Level_Filter ? 1 : 0).Append(',')
                   .Append(Quote(string.Join(" + ", zone.Value_Edge_Names))).Append(',')
                   .Append(Quote(string.Join(" + ", zone.Key_Level_Names))).Append(',')
                   .Append(Optional(zone.Nearest_Edge_Distance)).Append(',')
                   .Append(Optional(zone.Nearest_Key_Distance)).Append(',')
                   .Append(zone.Value_Context).Append(',')
                   .Append(zone.State).Append(',')
                   .Append(was_confirmed ? Time(zone.Confirmed_Et) : "").Append(',')
                   .Append(was_confirmed ? F(zone.Confirm_Close) : "").Append(',')
                   .Append(was_confirmed ? F(zone.Minutes_Active) : "").Append(',')
                   .Append(was_confirmed ? zone.Retests.ToString(CultureInfo.InvariantCulture) : "").Append(',')
                   .Append(was_confirmed ? zone.Holds.ToString(CultureInfo.InvariantCulture) : "").Append(',')
                   .Append(was_confirmed ? F(zone.Move_Away_30) : "").Append(',').Append(was_confirmed ? F(zone.Move_Through_30) : "").Append(',')
                   .Append(was_confirmed ? F(zone.Move_Away_60) : "").Append(',').Append(was_confirmed ? F(zone.Move_Through_60) : "");

                string path = Zone_Log_Path();
                if (_log_needs_header_rewrite)
                {
                    // a full recalculation replays all loaded history, so the file is rewritten from scratch
                    File.WriteAllText(path, Zone_Log_Header + Environment.NewLine);
                    _log_needs_header_rewrite = false;
                }
                File.AppendAllText(path, row + Environment.NewLine);
                _log_status = "log: " + Path.GetFileName(path);
            }
            catch (Exception error) { _log_status = "log error: " + error.GetType().Name; }
        }

        #endregion

        // =====================================================================
        #region Drawing

        private static readonly Color Low_Zone_Color = Color.FromArgb(0, 175, 170);    // print at a low (selling absorbed / exhausted)
        private static readonly Color High_Zone_Color = Color.FromArgb(240, 95, 50);   // print at a high (buying absorbed / exhausted)
        private static readonly Color Muted_Color = Color.FromArgb(150, 150, 160);
        private static readonly Color Warning_Color = Color.FromArgb(240, 180, 40);
        private static readonly Color Panel_Background = Color.FromArgb(200, 20, 22, 28);
        private static readonly Color Panel_Text = Color.FromArgb(225, 225, 230);

        private static Color With_Alpha(Color color, int alpha) => Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), color.R, color.G, color.B);

        private void Draw_Text(RenderContext context, string text, RenderFont font, Color color, int x, int y)
        {
            var size = context.MeasureString(text, font);
            context.DrawString(text, font, color, new Rectangle(x, y, size.Width + 2, size.Height));
        }

        private static void Draw_Dashed_Line(RenderContext context, RenderPen pen, int x1, int y1, int x2, int y2, int dash = 6, int gap = 4)
        {
            if (y1 == y2)
            {
                int start = Math.Min(x1, x2), end = Math.Max(x1, x2);
                for (int x = start; x < end; x += dash + gap) context.DrawLine(pen, x, y1, Math.Min(x + dash, end), y1);
            }
            else
            {
                int start = Math.Min(y1, y2), end = Math.Max(y1, y2);
                for (int y = start; y < end; y += dash + gap) context.DrawLine(pen, x1, y, x1, Math.Min(y + dash, end));
            }
        }

        private string Zone_Label(Absorption_Zone zone)
        {
            string kind = zone.Zone_Type == "absorption" ? "ABSORPTION" : "EXHAUSTION";
            string text = $"{kind} · {zone.Side_Text} · {Levels_Text(zone, 3)}";
            if (Show_Zone_Stats)
            {
                if (zone.Zone_Type == "absorption")
                {
                    text += $" · {zone.Heavy_Ratio:0.0}x vol";
                    if (zone.Big_Trade_Contracts_In_Band > 0) text += $" · big {zone.Big_Trade_Contracts_In_Band:0}";
                }
                else text += $" · thin {zone.Low_Volume_Ratio:0.00}x" + (zone.Fade_Percent > 0 ? $" · fade {zone.Fade_Percent:0}%" : "");
            }
            if (zone.Retests > 0) text += $" · held {zone.Holds}/{zone.Retests}";
            return text;
        }

        protected override void OnRender(RenderContext context, DrawingLayouts layout)
        {
            if (ChartInfo == null) return;
            var region = Container.Region;
            var font = new RenderFont("Arial", Font_Size);
            var small_font = new RenderFont("Arial", Math.Max(7, Font_Size - 1));
            var bold_font = new RenderFont("Arial", Font_Size + 1);

            if (_is_one_minute_chart == false)
            {
                if (Show_Panel) Draw_Panel(context, region, font, bold_font, new List<(string, Color, bool)> { ("Absorption Zones runs on 1-minute charts.", Warning_Color, true) });
                return;
            }

            int oldest_session_to_draw = _session_index - Show_Past_Sessions;
            foreach (var zone in _zones)
            {
                if (zone.Session_Index < oldest_session_to_draw) continue;
                if (zone.State == "rejected") continue;
                if (zone.Is_Final && !Show_Finished_Zones) continue;
                int end_bar = zone.Is_Final ? zone.Final_Bar : CurrentBar - 1;
                if (end_bar < FirstVisibleBarNumber || zone.Formed_Bar > LastVisibleBarNumber) continue;

                int x_start = Math.Max(region.Left, ChartInfo.GetXByBar(zone.Formed_Bar));
                int x_end = zone.Is_Final ? Math.Min(region.Right, ChartInfo.GetXByBar(end_bar)) : region.Right;
                if (x_end <= x_start) x_end = x_start + 4;
                int y_top = ChartInfo.GetYByPrice(zone.Zone_Top);
                int y_bottom = ChartInfo.GetYByPrice(zone.Zone_Bottom);
                if (y_bottom < y_top) { var swap = y_top; y_top = y_bottom; y_bottom = swap; }
                if (y_bottom - y_top < 2) y_bottom = y_top + 2;

                bool muted = Level_Filter_Mode == ZoneLevelFilterMode.Anywhere && !zone.Passed_Strict_Filter;
                Color base_color = muted ? Muted_Color : zone.Direction == 1 ? Low_Zone_Color : High_Zone_Color;
                bool is_absorption = zone.Zone_Type == "absorption";
                bool is_forming = zone.State == "forming";
                int fill_alpha = zone.Is_Final ? (is_absorption ? 25 : 15) : is_forming ? 20 : (is_absorption ? 55 : 35);
                int border_alpha = zone.Is_Final ? 90 : 230;
                context.FillRectangle(With_Alpha(base_color, fill_alpha), new Rectangle(x_start, y_top, x_end - x_start, y_bottom - y_top));

                var border_pen = new RenderPen(With_Alpha(base_color, border_alpha), 1);
                if (is_absorption && !is_forming)
                {
                    context.DrawLine(border_pen, x_start, y_top, x_end, y_top);
                    context.DrawLine(border_pen, x_start, y_bottom, x_end, y_bottom);
                    context.DrawLine(border_pen, x_start, y_top, x_start, y_bottom);
                    context.DrawLine(border_pen, x_end, y_top, x_end, y_bottom);
                }
                else
                {
                    Draw_Dashed_Line(context, border_pen, x_start, y_top, x_end, y_top);
                    Draw_Dashed_Line(context, border_pen, x_start, y_bottom, x_end, y_bottom);
                    Draw_Dashed_Line(context, border_pen, x_start, y_top, x_start, y_bottom);
                    Draw_Dashed_Line(context, border_pen, x_end, y_top, x_end, y_bottom);
                }

                string label = Zone_Label(zone);
                if (is_forming) label += " · confirming…";
                else if (zone.Is_Final) label = zone.State + " · " + label;
                var label_size = context.MeasureString(label, small_font);
                int label_x = zone.Is_Final ? Math.Min(region.Right - label_size.Width - 6, x_end + 4) : region.Right - label_size.Width - 6;
                int label_y = zone.Direction == 1 ? y_bottom + 2 : y_top - label_size.Height - 2;
                Draw_Text(context, label, small_font, zone.Is_Final ? With_Alpha(base_color, 150) : base_color, Math.Max(region.Left, label_x), label_y);
            }

            if (Show_Panel) Draw_Panel(context, region, font, bold_font, Build_Panel_Lines());
        }

        private List<(string text, Color color, bool bold)> Build_Panel_Lines()
        {
            var lines = new List<(string text, Color color, bool bold)>();
            lines.Add(("Absorption Zones", Panel_Text, true));

            var live = _zones.Where(z => z.State == "active" || z.State == "forming").OrderByDescending(z => z.Formed_Bar).Take(4).ToList();
            if (live.Count == 0) lines.Add(("No active zones", Muted_Color, false));
            foreach (var zone in live)
            {
                string kind = zone.Zone_Type == "absorption" ? "ABS" : "EXH";
                string status = zone.State == "forming" ? "confirming" : zone.Retests > 0 ? $"held {zone.Holds}/{zone.Retests}" : "untested";
                lines.Add(($"{kind} · {zone.Side_Text} · {Levels_Text(zone, 2)} · {Price_Text(zone.Zone_Bottom)}–{Price_Text(zone.Zone_Top)} · {zone.Formed_Et:HH:mm} · {status}",
                    zone.Direction == 1 ? Low_Zone_Color : High_Zone_Color, false));
            }

            var today = _zones.Where(z => z.Session_Index == _session_index && z.State != "rejected").ToList();
            lines.Add(($"This session: {today.Count(z => z.Zone_Type == "absorption")} absorption · {today.Count(z => z.Zone_Type == "exhaustion")} exhaustion · {today.Count(z => z.State == "broken")} broken",
                Muted_Color, false));

            string status_line = _big_trades_loaded ? "big trades: loaded" : "big trades: not loaded";
            if (Use_Trade_Windows) status_line += " · windows on";
            if (Gex_Mode == ZoneGexSourceMode.GexbotApi) status_line += $" · GEX {Short_Ticker(Gex_Ticker_A)}: {_gex_status_a}";
            if (_log_status != "") status_line += " · " + _log_status;
            lines.Add((status_line, Muted_Color, false));
            return lines;
        }

        private void Draw_Panel(RenderContext context, Rectangle region, RenderFont font, RenderFont bold_font, List<(string text, Color color, bool bold)> lines)
        {
            int padding = 8, line_gap = 3, width = 0, height = padding * 2;
            foreach (var line in lines)
            {
                var size = context.MeasureString(line.text, line.bold ? bold_font : font);
                width = Math.Max(width, size.Width);
                height += size.Height + line_gap;
            }
            width += padding * 2 + 4;

            bool left = Panel_Position == ZonePanelCorner.TopLeft || Panel_Position == ZonePanelCorner.BottomLeft;
            bool top = Panel_Position == ZonePanelCorner.TopLeft || Panel_Position == ZonePanelCorner.TopRight;
            int x = left ? region.Left + 10 : region.Right - width - 70;
            int y = top ? region.Top + 10 : region.Bottom - height - 10;
            context.FillRectangle(Panel_Background, new Rectangle(x, y, width, height));
            int text_y = y + padding;
            foreach (var line in lines)
            {
                var line_font = line.bold ? bold_font : font;
                Draw_Text(context, line.text, line_font, line.color, x + padding, text_y);
                text_y += context.MeasureString(line.text, line_font).Height + line_gap;
            }
        }

        #endregion
    }
}
