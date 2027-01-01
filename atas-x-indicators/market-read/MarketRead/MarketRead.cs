// Market Read — ATAS X full auction read: an extra layer of context on the chart.
//   1  data foundation   profiles, levels, 5m bars, CVD, volatility, relative volume, adaptive baselines, gamma
//   2  location          HVN / LVN zones, where price is against value, points of interest kept until dealt with
//   3  regime            Trend / Range / Chop / Unclear / Forming, with a 3-close hold and a strip along the bottom
//   4  direction         bias, which checks agree, prior-move context, the level that would flip it
//   5  ideas             A / B lineups, the Acceptance vs Denial engine (with absorption / exhaustion), idea boxes
//                        with yes/no evidence, missed ideas not re-offered
//   6  panel + logs      draggable, collapsible panel; 5m data log, points-of-interest log, ideas log
// It never places orders and never scores a trade.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ATAS.DataFeedsCore;
using ATAS.Indicators;
using MarketRead.Core;
using OFT.Rendering.Context;
using OFT.Rendering.Control;
using OFT.Rendering.Tools;
using TradeDirection = ATAS.Indicators.TradeDirection; // CumulativeTrade.Direction's type; ATAS.DataFeedsCore has a same-named enum

namespace CustomIndicators
{
    public enum Gex_Source_Mode { Gexbot_Api, Manual_Only }

    [DisplayName("Market Read")]
    public class MarketReadIndicator : Indicator
    {
        // =====================================================================
        #region Settings

        // ---- 01. Profiles
        [Display(Name = "Value area %", GroupName = "01. Profiles", Order = 1), Range(50, 90)]
        public int Value_Area_Percent { get; set; } = 70;
        [Display(Name = "Completed 1H profiles to keep", GroupName = "01. Profiles", Order = 2), Range(1, 12)]
        public int Hourly_Profiles_To_Keep { get; set; } = 3;
        [Display(Name = "Completed 15m profiles to keep", GroupName = "01. Profiles", Order = 3), Range(1, 16)]
        public int Fifteen_Minute_Profiles_To_Keep { get; set; } = 4;
        [Display(Name = "Completed 5m profiles to keep", GroupName = "01. Profiles", Order = 4), Range(1, 24)]
        public int Five_Minute_Profiles_To_Keep { get; set; } = 3;
        [Display(Name = "Use Asia high / low (18:00–02:00 ET)", GroupName = "01. Profiles", Order = 5)]
        public bool Use_Asia_Range { get; set; } = true;

        // ---- 02. Baselines
        [Display(Name = "Sessions in each baseline", GroupName = "02. Baselines", Order = 1), Range(3, 30)]
        public int Baseline_Sessions { get; set; } = 10;
        [Display(Name = "Sessions before same-time ATR / volume medians start", GroupName = "02. Baselines", Order = 2), Range(1, 30)]
        public int Same_Time_Median_Minimum_Sessions { get; set; } = 5;
        [Display(Name = "5m ATR length", GroupName = "02. Baselines", Order = 3), Range(2, 100)]
        public int Atr_Length { get; set; } = 14;
        [Display(Name = "Quiet below (x same-time ATR)", GroupName = "02. Baselines", Order = 4)]
        public decimal Quiet_Atr_Ratio { get; set; } = 0.7m;
        [Display(Name = "Expanded above (x same-time ATR)", GroupName = "02. Baselines", Order = 5)]
        public decimal Expanded_Atr_Ratio { get; set; } = 1.5m;
        [Display(Name = "Efficiency: Chop below percentile", GroupName = "02. Baselines", Order = 6), Range(1, 99)]
        public int Chop_Efficiency_Percentile { get; set; } = 30;
        [Display(Name = "Efficiency: Trend above percentile", GroupName = "02. Baselines", Order = 7), Range(1, 99)]
        public int Trend_Efficiency_Percentile { get; set; } = 70;
        [Display(Name = "Efficiency fallback: Chop below", GroupName = "02. Baselines", Order = 8)]
        public decimal Chop_Efficiency_Fallback { get; set; } = 0.20m;
        [Display(Name = "Efficiency fallback: Trend above", GroupName = "02. Baselines", Order = 9)]
        public decimal Trend_Efficiency_Fallback { get; set; } = 0.45m;

        // ---- 03. Gamma (same feed as Acceptance vs Denial)
        private Gex_Source_Mode _gex_mode = Gex_Source_Mode.Gexbot_Api;
        private string _gex_api_key = "", _gex_ticker_a = "NQ_NDX", _gex_ticker_b = "QQQ";
        private bool _gex_use_b = true;
        private Gex_Expiry_Choice _gex_expiry = Gex_Expiry_Choice.Zero;
        private Gex_Wall_Choice _gex_walls_by = Gex_Wall_Choice.Volume;
        private int _gex_refresh_seconds = 30;

        [Display(Name = "Gamma source", GroupName = "03. Gamma", Order = 1)]
        public Gex_Source_Mode Gex_Mode { get => _gex_mode; set { _gex_mode = value; Restart_Gex_Polling(); } }
        [Display(Name = "Gexbot API key", GroupName = "03. Gamma", Order = 2)]
        public string Gex_Api_Key { get => _gex_api_key; set { _gex_api_key = (value ?? "").Trim(); Restart_Gex_Polling(); } }
        [Display(Name = "Ticker A (NQ_NDX = already NQ prices)", GroupName = "03. Gamma", Order = 3)]
        public string Gex_Ticker_A { get => _gex_ticker_a; set { _gex_ticker_a = (value ?? "").Trim(); Restart_Gex_Polling(); } }
        [Display(Name = "Use ticker B", GroupName = "03. Gamma", Order = 4)]
        public bool Gex_Use_Ticker_B { get => _gex_use_b; set { _gex_use_b = value; Restart_Gex_Polling(); } }
        [Display(Name = "Ticker B (QQQ, converted to chart price)", GroupName = "03. Gamma", Order = 5)]
        public string Gex_Ticker_B { get => _gex_ticker_b; set { _gex_ticker_b = (value ?? "").Trim(); Restart_Gex_Polling(); } }
        [Display(Name = "Expiry", GroupName = "03. Gamma", Order = 6)]
        public Gex_Expiry_Choice Gex_Expiry { get => _gex_expiry; set { _gex_expiry = value; Restart_Gex_Polling(); } }
        [Display(Name = "Walls by", GroupName = "03. Gamma", Order = 7)]
        public Gex_Wall_Choice Gex_Walls_By { get => _gex_walls_by; set { _gex_walls_by = value; _gamma_feed.Walls_By = value; } }
        [Display(Name = "Refresh every (seconds)", GroupName = "03. Gamma", Order = 8), Range(5, 3600)]
        public int Gex_Refresh_Seconds { get => _gex_refresh_seconds; set { _gex_refresh_seconds = value; Restart_Gex_Polling(); } }
        [Display(Name = "Manual call wall, chart price (0 = off)", GroupName = "03. Gamma", Order = 10)]
        public decimal Manual_Call_Wall { get; set; }
        [Display(Name = "Manual put wall, chart price (0 = off)", GroupName = "03. Gamma", Order = 11)]
        public decimal Manual_Put_Wall { get; set; }
        [Display(Name = "Manual gamma flip, chart price (0 = off)", GroupName = "03. Gamma", Order = 12)]
        public decimal Manual_Gamma_Flip { get; set; }
        [Display(Name = "Extra key level 1 (0 = off)", GroupName = "03. Gamma", Order = 13)]
        public decimal Extra_Level_1 { get; set; }
        [Display(Name = "Extra key level 2 (0 = off)", GroupName = "03. Gamma", Order = 14)]
        public decimal Extra_Level_2 { get; set; }

        // ---- 04. Order flow
        [Display(Name = "Days of trades to load (needs 10+ for adaptive sizes)", GroupName = "04. Order flow", Order = 1), Range(1, 20)]
        public int Trade_Days_To_Load { get; set; } = 11;
        [Display(Name = "Big trade = this percentile of trade sizes", GroupName = "04. Order flow", Order = 2), Range(90, 100)]
        public decimal Big_Trade_Percentile { get; set; } = 99m;
        [Display(Name = "Fallback big trade, Asia", GroupName = "04. Order flow", Order = 3), Range(1, 100000)]
        public int Big_Trade_Fallback_Asia { get; set; } = 15;
        [Display(Name = "Fallback big trade, London", GroupName = "04. Order flow", Order = 4), Range(1, 100000)]
        public int Big_Trade_Fallback_London { get; set; } = 30;
        [Display(Name = "Fallback big trade, Premarket", GroupName = "04. Order flow", Order = 5), Range(1, 100000)]
        public int Big_Trade_Fallback_Premarket { get; set; } = 30;
        [Display(Name = "Fallback big trade, New York", GroupName = "04. Order flow", Order = 6), Range(1, 100000)]
        public int Big_Trade_Fallback_New_York { get; set; } = 50;
        [Display(Name = "Imbalance ratio (3 = 300%)", GroupName = "04. Order flow", Order = 7)]
        public decimal Imbalance_Ratio { get; set; } = 3.0m;
        [Display(Name = "Imbalance minimum volume", GroupName = "04. Order flow", Order = 8)]
        public decimal Imbalance_Minimum_Volume { get; set; } = 5m;
        [Display(Name = "Rows for a stacked imbalance", GroupName = "04. Order flow", Order = 9), Range(2, 10)]
        public int Stacked_Rows_Needed { get; set; } = 3;

        // ---- 05. Location and points of interest
        [Display(Name = "HVN / LVN from session profile", GroupName = "05. Location & points of interest", Order = 1)]
        public bool Nodes_From_Session { get; set; } = true;
        [Display(Name = "HVN / LVN from prior-day profile", GroupName = "05. Location & points of interest", Order = 2)]
        public bool Nodes_From_Prior_Day { get; set; } = true;
        [Display(Name = "HVN / LVN from weekly profile", GroupName = "05. Location & points of interest", Order = 3)]
        public bool Nodes_From_Weekly { get; set; } = true;
        [Display(Name = "HVN peak ≥ (x average row volume)", GroupName = "05. Location & points of interest", Order = 4)]
        public decimal Hvn_Volume_Multiple { get; set; } = 1.5m;
        [Display(Name = "LVN under (x average row volume)", GroupName = "05. Location & points of interest", Order = 5)]
        public decimal Lvn_Volume_Multiple { get; set; } = 0.5m;
        [Display(Name = "Node smoothing (± ticks)", GroupName = "05. Location & points of interest", Order = 6), Range(0, 100)]
        public int Node_Smoothing_Ticks { get; set; } = 8;
        [Display(Name = "Value edge = within (x 5m ATR) of VAH / VAL", GroupName = "05. Location & points of interest", Order = 7)]
        public decimal Value_Edge_Tolerance_Atr { get; set; } = 0.25m;
        [Display(Name = "Track poor highs / lows", GroupName = "05. Location & points of interest", Order = 10)]
        public bool Track_Poor_Extremes { get; set; } = true;
        [Display(Name = "Poor highs / lows from 1H profiles too", GroupName = "05. Location & points of interest", Order = 11)]
        public bool Poor_Extremes_From_1H { get; set; } = true;
        [Display(Name = "Track single prints", GroupName = "05. Location & points of interest", Order = 12)]
        public bool Track_Single_Prints { get; set; } = true;
        [Display(Name = "Single prints: minimum ticks", GroupName = "05. Location & points of interest", Order = 13), Range(2, 200)]
        public int Single_Print_Minimum_Ticks { get; set; } = 12;
        [Display(Name = "Track naked POCs", GroupName = "05. Location & points of interest", Order = 14)]
        public bool Track_Naked_Pocs { get; set; } = true;
        [Display(Name = "Naked POCs from 1H profiles too", GroupName = "05. Location & points of interest", Order = 15)]
        public bool Naked_Pocs_From_1H { get; set; } = true;
        [Display(Name = "Track high-delta zones", GroupName = "05. Location & points of interest", Order = 16)]
        public bool Track_High_Delta_Zones { get; set; } = true;
        [Display(Name = "High delta = this percentile of 5m |delta|", GroupName = "05. Location & points of interest", Order = 17), Range(50, 100)]
        public decimal High_Delta_Percentile { get; set; } = 95m;
        [Display(Name = "Track stacked imbalance zones", GroupName = "05. Location & points of interest", Order = 18)]
        public bool Track_Stacked_Imbalance_Zones { get; set; } = true;
        [Display(Name = "Track big-trade clusters", GroupName = "05. Location & points of interest", Order = 19)]
        public bool Track_Big_Trade_Clusters { get; set; } = true;
        [Display(Name = "Big-trade cluster: prints needed", GroupName = "05. Location & points of interest", Order = 20), Range(2, 20)]
        public int Big_Trade_Cluster_Prints { get; set; } = 3;
        [Display(Name = "Keep points for (days)", GroupName = "05. Location & points of interest", Order = 21), Range(1, 60)]
        public int Poi_Keep_Days { get; set; } = 10;
        [Display(Name = "Points shown above / below price", GroupName = "05. Location & points of interest", Order = 22), Range(1, 15)]
        public int Poi_Shown_Per_Side { get; set; } = 3;

        // ---- 06. Regime, direction and ideas
        [Display(Name = "Regime: rows needed (of 7)", GroupName = "06. Regime, direction & ideas", Order = 1), Range(2, 7)]
        public int Regime_Rows_Needed { get; set; } = 4;
        [Display(Name = "Regime: closes a new regime must hold", GroupName = "06. Regime, direction & ideas", Order = 2), Range(1, 10)]
        public int Regime_Hold_Closes { get; set; } = 3;
        [Display(Name = "Forming: minutes after the Asia / London / NY opens", GroupName = "06. Regime, direction & ideas", Order = 3), Range(0, 120)]
        public int Forming_Minutes_After_Open { get; set; } = 30;
        [Display(Name = "Zone width (x 5m ATR)", GroupName = "06. Regime, direction & ideas", Order = 4)]
        public decimal Zone_Width_Atr { get; set; } = 0.35m;
        [Display(Name = "Score for an A zone", GroupName = "06. Regime, direction & ideas", Order = 5), Range(2, 30)]
        public int Tier_A_Score { get; set; } = 8;
        [Display(Name = "Score for a B zone", GroupName = "06. Regime, direction & ideas", Order = 6), Range(1, 30)]
        public int Tier_B_Score { get; set; } = 5;
        [Display(Name = "Acceptance score needed", GroupName = "06. Regime, direction & ideas", Order = 7), Range(10, 100)]
        public int Accept_Score_Needed { get; set; } = 40;
        [Display(Name = "Denial score needed", GroupName = "06. Regime, direction & ideas", Order = 8), Range(10, 100)]
        public int Deny_Score_Needed { get; set; } = 40;
        [Display(Name = "Enter on the first pullback (off = on the verdict)", GroupName = "06. Regime, direction & ideas", Order = 9)]
        public bool Enter_On_First_Pullback { get; set; } = true;
        [Display(Name = "Bars to wait for the pullback", GroupName = "06. Regime, direction & ideas", Order = 10), Range(1, 30)]
        public int Pullback_Wait_Bars { get; set; } = 6;
        [Display(Name = "\"Room\" = reference level at least this many R away", GroupName = "06. Regime, direction & ideas", Order = 11)]
        public decimal Minimum_Room_R { get; set; } = 2m;
        [Display(Name = "Show reference target", GroupName = "06. Regime, direction & ideas", Order = 12)]
        public bool Show_Reference_Target { get; set; } = true;
        [Display(Name = "Dollars per point (1 MNQ = 2)", GroupName = "06. Regime, direction & ideas", Order = 13)]
        public decimal Point_Value_Dollars { get; set; } = 2m;
        [Display(Name = "Missed idea not re-offered for (minutes)", GroupName = "06. Regime, direction & ideas", Order = 14), Range(0, 600)]
        public int Missed_Idea_Block_Minutes { get; set; } = 30;

        // ---- 07. Display
        [Display(Name = "Show read panel", GroupName = "07. Display", Order = 0)]
        public bool Show_Read_Panel { get; set; } = true;
        [Display(Name = "Show idea boxes", GroupName = "07. Display", Order = 12)]
        public bool Show_Idea_Boxes { get; set; } = true;
        [Display(Name = "Show outline boxes (ideas the regime doesn't fill)", GroupName = "07. Display", Order = 13)]
        public bool Show_Outline_Boxes { get; set; } = true;
        [Display(Name = "Show regime strip", GroupName = "07. Display", Order = 14)]
        public bool Show_Regime_Strip { get; set; } = true;
        [Browsable(false)] public int Panel_Offset_X { get; set; } = 10;
        [Browsable(false)] public int Panel_Offset_Y { get; set; } = 10;
        [Browsable(false)] public bool Panel_Collapsed { get; set; }
        [Display(Name = "Show HVN / LVN zones", GroupName = "07. Display", Order = 10)]
        public bool Show_Nodes { get; set; } = true;
        [Display(Name = "Show points of interest", GroupName = "07. Display", Order = 11)]
        public bool Show_Points_Of_Interest { get; set; } = true;
        [Display(Name = "Show levels", GroupName = "07. Display", Order = 1)]
        public bool Show_Levels { get; set; } = true;
        [Display(Name = "Show 15m and 5m levels", GroupName = "07. Display", Order = 2)]
        public bool Show_Fast_Profile_Levels { get; set; } = false;
        [Display(Name = "Show data check panel", GroupName = "07. Display", Order = 3)]
        public bool Show_Data_Panel { get; set; } = false;
        [Display(Name = "Font size", GroupName = "07. Display", Order = 4), Range(7, 20)]
        public int Font_Size { get; set; } = 9;
        [Display(Name = "Panel opacity %", GroupName = "07. Display", Order = 5), Range(20, 100)]
        public int Panel_Opacity_Percent { get; set; } = 80;

        // ---- 08. Logs
        [Display(Name = "Write logs: 5m data, points of interest, ideas (CSV)", GroupName = "08. Logs", Order = 1)]
        public bool Write_Data_Log { get; set; } = true;
        [Display(Name = "Log folder (blank = Documents/MarketRead)", GroupName = "08. Logs", Order = 2)]
        public string Data_Log_Folder { get; set; } = "";

        #endregion

        // =====================================================================
        #region State

        private readonly Gexbot_Feed _gamma_feed = new Gexbot_Feed();
        private Trade_Size_Baseline _trade_sizes;
        private Market_Read_Engine _engine;
        private Market_Data_Foundation _foundation;   // = _engine.Foundation
        private Location_Read _current_location = new Location_Read();
        private int _last_processed_bar = -1;
        private int _session_start_bar;
        private decimal _median_chart_bar_minutes = 1;
        private bool _has_footprint_data;
        private List<Market_Level> _current_levels = new List<Market_Level>();

        // data log
        private bool _log_needs_header_rewrite = true;
        private readonly StringBuilder _log_buffer = new StringBuilder();
        private string _log_status = "";

        #endregion

        public MarketReadIndicator() : base(true)
        {
            DenyToChangePanel = true;
            EnableCustomDrawing = true;
            SubscribeToDrawingEvents(DrawingLayouts.Final);
            DataSeries[0].IsHidden = true;
        }

        private Market_Read_Settings Build_Core_Settings() => new Market_Read_Settings
        {
            Tick_Size = InstrumentInfo?.TickSize > 0 ? InstrumentInfo.TickSize : 0.25m,
            Value_Area_Percent = Value_Area_Percent,
            Hourly_Profiles_To_Keep = Hourly_Profiles_To_Keep,
            Fifteen_Minute_Profiles_To_Keep = Fifteen_Minute_Profiles_To_Keep,
            Five_Minute_Profiles_To_Keep = Five_Minute_Profiles_To_Keep,
            Use_Asia_Range = Use_Asia_Range,
            Atr_Length = Atr_Length,
            Baseline_Sessions = Baseline_Sessions,
            Same_Time_Median_Minimum_Sessions = Same_Time_Median_Minimum_Sessions,
            Quiet_Atr_Ratio = Quiet_Atr_Ratio,
            Expanded_Atr_Ratio = Expanded_Atr_Ratio,
            Chop_Efficiency_Percentile = Chop_Efficiency_Percentile,
            Trend_Efficiency_Percentile = Trend_Efficiency_Percentile,
            Chop_Efficiency_Fallback = Chop_Efficiency_Fallback,
            Trend_Efficiency_Fallback = Trend_Efficiency_Fallback,
            Big_Trade_Percentile = Big_Trade_Percentile,
            Big_Trade_Fallback_Asia = Big_Trade_Fallback_Asia,
            Big_Trade_Fallback_London = Big_Trade_Fallback_London,
            Big_Trade_Fallback_Premarket = Big_Trade_Fallback_Premarket,
            Big_Trade_Fallback_New_York = Big_Trade_Fallback_New_York,
            Imbalance_Ratio = Imbalance_Ratio,
            Imbalance_Minimum_Volume = Imbalance_Minimum_Volume,
            Stacked_Rows_Needed = Stacked_Rows_Needed,
            Nodes_From_Session = Nodes_From_Session,
            Nodes_From_Prior_Day = Nodes_From_Prior_Day,
            Nodes_From_Weekly = Nodes_From_Weekly,
            Hvn_Volume_Multiple = Hvn_Volume_Multiple,
            Lvn_Volume_Multiple = Lvn_Volume_Multiple,
            Node_Smoothing_Ticks = Node_Smoothing_Ticks,
            Value_Edge_Tolerance_Atr = Value_Edge_Tolerance_Atr,
            Track_Poor_Extremes = Track_Poor_Extremes,
            Poor_Extremes_From_1H = Poor_Extremes_From_1H,
            Track_Single_Prints = Track_Single_Prints,
            Single_Print_Minimum_Ticks = Single_Print_Minimum_Ticks,
            Track_Naked_Pocs = Track_Naked_Pocs,
            Naked_Pocs_From_1H = Naked_Pocs_From_1H,
            Track_High_Delta_Zones = Track_High_Delta_Zones,
            High_Delta_Percentile = High_Delta_Percentile,
            Track_Stacked_Imbalance_Zones = Track_Stacked_Imbalance_Zones,
            Track_Big_Trade_Clusters = Track_Big_Trade_Clusters,
            Big_Trade_Cluster_Prints = Big_Trade_Cluster_Prints,
            Poi_Keep_Days = Poi_Keep_Days,
            Poi_Shown_Per_Side = Poi_Shown_Per_Side,
            Regime_Rows_Needed = Regime_Rows_Needed,
            Regime_Hold_Closes = Regime_Hold_Closes,
            Forming_Minutes_After_Open = Forming_Minutes_After_Open,
            Zone_Width_Atr = Zone_Width_Atr,
            Tier_A_Score = Tier_A_Score,
            Tier_B_Score = Tier_B_Score,
            Accept_Score_Needed = Accept_Score_Needed,
            Deny_Score_Needed = Deny_Score_Needed,
            Enter_On_First_Pullback = Enter_On_First_Pullback,
            Pullback_Wait_Bars = Pullback_Wait_Bars,
            Minimum_Room_R = Minimum_Room_R,
            Show_Reference_Target = Show_Reference_Target,
            Point_Value_Dollars = Point_Value_Dollars,
            Missed_Idea_Block_Minutes = Missed_Idea_Block_Minutes,
            Manual_Call_Wall = Manual_Call_Wall,
            Manual_Put_Wall = Manual_Put_Wall,
            Manual_Gamma_Flip = Manual_Gamma_Flip,
            Extra_Level_1 = Extra_Level_1,
            Extra_Level_2 = Extra_Level_2,
        };

        protected override void OnRecalculate()
        {
            var core_settings = Build_Core_Settings();
            _trade_sizes = _trade_sizes ?? new Trade_Size_Baseline(core_settings);

            // a recalculation we caused (trade history just arrived) keeps the trades; any other one reloads them
            if (_keep_trades_on_recalculate) _keep_trades_on_recalculate = false;
            else
            {
                lock (_big_trade_lock) { _big_trades_by_bar.Clear(); _live_trade_sizes.Clear(); }
                _trade_sizes.Clear();
                _trades_requested = false;
            }

            _engine = new Market_Read_Engine(core_settings, _trade_sizes, _gamma_feed);
            _foundation = _engine.Foundation;
            _current_location = new Location_Read();
            _last_processed_bar = -1;
            _session_start_bar = 0;
            _has_footprint_data = false;
            _current_levels = new List<Market_Level>();
            _log_needs_header_rewrite = true;
            _log_buffer.Clear();
            _poi_log_needs_header_rewrite = true;
            _poi_log_buffer.Clear();
            _idea_log_needs_header_rewrite = true;
            _idea_log_buffer.Clear();
        }

        protected override void OnCalculate(int bar, decimal value)
        {
            if (_foundation == null) OnRecalculate();
            if (!_gamma_feed.Is_Running && Gex_Mode == Gex_Source_Mode.Gexbot_Api && _gamma_feed.Snapshot_A.Status == "") Restart_Gex_Polling();

            int last_closed_bar = bar - 1;   // the forming bar never changes the foundation
            while (_last_processed_bar < last_closed_bar)
            {
                _last_processed_bar++;
                Process_Closed_Bar(_last_processed_bar);
            }
            if (bar >= CurrentBar - 1) { Flush_Data_Log(); Flush_Poi_Log(); Flush_Idea_Log(); }

            if (!_trades_requested && bar >= CurrentBar - 1 && CurrentBar > 2)
            {
                _trades_requested = true;
                try
                {
                    var last_time = GetCandle(CurrentBar - 1).Time;
                    int from_bar = Find_Bar_At_Time(last_time.AddDays(-Trade_Days_To_Load));
                    RequestForCumulativeTrades(new CumulativeTradesRequest(GetCandle(Math.Max(0, from_bar)).Time));
                }
                catch { /* trades unavailable: the fixed big-trade sizes still work */ }
            }
        }

        // =====================================================================
        #region Feeding the foundation

        private void Process_Closed_Bar(int bar_index)
        {
            var candle = GetCandle(bar_index);
            var next_candle_time = bar_index + 1 <= CurrentBar - 1 ? GetCandle(bar_index + 1).Time : candle.Time.AddMinutes(1);

            var input_bar = new Input_Bar
            {
                Chart_Bar_Index = bar_index,
                Time_Utc = candle.Time,
                End_Time_Utc = next_candle_time > candle.Time ? next_candle_time : candle.Time.AddMinutes(1),
                Open = candle.Open,
                High = candle.High,
                Low = candle.Low,
                Close = candle.Close,
                Volume = candle.Volume,
                Delta = candle.Delta,
                Big_Trades = Big_Trades_At(bar_index),
            };
            try
            {
                var all_price_levels = candle.GetAllPriceLevels();
                if (all_price_levels != null)
                    foreach (var price_level in all_price_levels)
                        input_bar.Price_Levels.Add(new Price_Level_Volume { Price = price_level.Price, Volume = price_level.Volume, Bid = price_level.Bid, Ask = price_level.Ask });
            }
            catch { /* no footprint: the profiles spread each bar's volume over its range */ }
            if (input_bar.Price_Levels.Count > 0) _has_footprint_data = true;

            Track_Chart_Bar_Length(bar_index, candle.Time, next_candle_time);

            var result = _engine.Add_Closed_Bar(input_bar);
            if (result.Started_New_Globex_Day) _session_start_bar = bar_index;
            if (result.Closed_Five_Minute_Bar != null) Buffer_Data_Log_Row(result.Closed_Five_Minute_Bar);
            foreach (var poi_event in _engine.Points_Of_Interest.Take_Events()) Buffer_Poi_Log_Row(poi_event);
            foreach (var finished_idea in _engine.Ideas.Take_Finished_For_Log()) Buffer_Idea_Log_Row(finished_idea);
            // only the latest read is drawn, so skip rebuilding it while history replays
            if (bar_index >= CurrentBar - 3)
            {
                _current_levels = _foundation.Build_Levels(DateTime.UtcNow);
                _current_location = _engine.Current_Location();
            }
        }

        // the foundation is built for 1-minute bars (anything up to 5 minutes works); warn on anything slower
        private readonly List<decimal> _chart_bar_minutes_samples = new List<decimal>();
        private void Track_Chart_Bar_Length(int bar_index, DateTime bar_time, DateTime next_bar_time)
        {
            if (_chart_bar_minutes_samples.Count >= 200 || bar_index + 1 > CurrentBar - 1) return;
            decimal minutes = (decimal)(next_bar_time - bar_time).TotalMinutes;
            if (minutes <= 0 || minutes > 60) return;
            _chart_bar_minutes_samples.Add(minutes);
            _median_chart_bar_minutes = Stats.Median(_chart_bar_minutes_samples);
        }

        #endregion

        // =====================================================================
        #region Trades: sizes for the adaptive baseline, big prints for the bars

        private readonly object _big_trade_lock = new object();
        private readonly Dictionary<int, List<Big_Trade_Print>> _big_trades_by_bar = new Dictionary<int, List<Big_Trade_Print>>();
        private readonly Dictionary<CumulativeTrade, (decimal last_size, int bar, Big_Trade_Print print)> _live_trade_sizes
            = new Dictionary<CumulativeTrade, (decimal, int, Big_Trade_Print)>();
        private bool _trades_requested, _keep_trades_on_recalculate;
        private int _trades_loaded;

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

        private static int Direction_Of(CumulativeTrade trade) =>
            trade.Direction == TradeDirection.Buy ? 1 : trade.Direction == TradeDirection.Sell ? -1 : 0;

        private static Big_Trade_Print To_Print(CumulativeTrade trade) => new Big_Trade_Print
        {
            Time_Utc = trade.Time,
            Volume = trade.Volume,
            Direction = Direction_Of(trade),
            Price = trade.Direction == TradeDirection.Sell ? Math.Min(trade.FirstPrice, trade.Lastprice) : Math.Max(trade.FirstPrice, trade.Lastprice)
        };

        private bool Is_Big(CumulativeTrade trade)
        {
            if (Direction_Of(trade) == 0) return false;
            var (day, phase) = Globex_Day_And_Phase(trade.Time);
            return trade.Volume >= _trade_sizes.Big_Trade_Size_For(day, phase).size;
        }

        private (DateTime day, Session_Phase phase) Globex_Day_And_Phase(DateTime time_utc)
        {
            DateTime time_et = _foundation.Clock.To_Eastern(time_utc);
            return (Market_Clock.Globex_Day_Of(time_et), Market_Clock.Phase_Of(time_et));
        }

        private void Store_Print(int bar, Big_Trade_Print print)
        {
            if (!_big_trades_by_bar.TryGetValue(bar, out var list)) _big_trades_by_bar[bar] = list = new List<Big_Trade_Print>();
            list.Add(print);
        }

        protected override void OnCumulativeTradesResponse(CumulativeTradesRequest request, IEnumerable<CumulativeTrade> cumulativeTrades)
        {
            if (_foundation == null || _trade_sizes == null) return;
            try
            {
                var all_trades = cumulativeTrades.ToList();
                // 1) every trade size goes into the per-phase histograms first...
                _trade_sizes.Clear();
                foreach (var trade in all_trades)
                {
                    if (Direction_Of(trade) == 0) continue;
                    var (day, phase) = Globex_Day_And_Phase(trade.Time);
                    _trade_sizes.Add_Trade(day, phase, trade.Volume);
                }
                // 2) ...then each trade is judged against the size from the sessions BEFORE its own day
                lock (_big_trade_lock)
                {
                    _big_trades_by_bar.Clear();
                    foreach (var trade in all_trades)
                        if (Is_Big(trade)) Store_Print(Find_Bar_At_Time(trade.Time), To_Print(trade));
                }
                _trades_loaded = all_trades.Count;
                _keep_trades_on_recalculate = true;
                RecalculateValues();
            }
            catch { }
        }

        protected override void OnCumulativeTrade(CumulativeTrade trade) => Live_Trade(trade);
        protected override void OnUpdateCumulativeTrade(CumulativeTrade trade) => Live_Trade(trade);

        private void Live_Trade(CumulativeTrade trade)
        {
            if (_foundation == null || _trade_sizes == null || Direction_Of(trade) == 0) return;
            lock (_big_trade_lock)
            {
                var (day, phase) = Globex_Day_And_Phase(trade.Time);
                if (_live_trade_sizes.TryGetValue(trade, out var known))
                {
                    _trade_sizes.Resize_Trade(day, phase, known.last_size, trade.Volume);
                    if (known.print != null) { known.print.Volume = trade.Volume; known.print.Price = To_Print(trade).Price; }
                    else if (Is_Big(trade))
                    {
                        var new_print = To_Print(trade);
                        Store_Print(known.bar, new_print);
                        known.print = new_print;
                    }
                    _live_trade_sizes[trade] = (trade.Volume, known.bar, known.print);
                    return;
                }
                _trade_sizes.Add_Trade(day, phase, trade.Volume);
                int bar = Find_Bar_At_Time(trade.Time);
                Big_Trade_Print print = null;
                if (Is_Big(trade)) { print = To_Print(trade); Store_Print(bar, print); }
                _live_trade_sizes[trade] = (trade.Volume, bar, print);
                if (_live_trade_sizes.Count > 20000) _live_trade_sizes.Clear();
            }
        }

        private List<Big_Trade_Print> Big_Trades_At(int bar)
        {
            lock (_big_trade_lock) return _big_trades_by_bar.TryGetValue(bar, out var list) ? list.ToList() : new List<Big_Trade_Print>();
        }

        #endregion

        // =====================================================================
        #region Gamma

        private void Restart_Gex_Polling()
        {
            _gamma_feed.Stop();
            _gamma_feed.Api_Key = _gex_api_key;
            _gamma_feed.Ticker_A = _gex_ticker_a;
            _gamma_feed.Ticker_B = _gex_ticker_b;
            _gamma_feed.Use_Ticker_B = _gex_use_b;
            _gamma_feed.Expiry = _gex_expiry;
            _gamma_feed.Walls_By = _gex_walls_by;
            _gamma_feed.Refresh_Seconds = _gex_refresh_seconds;
            if (_gex_mode != Gex_Source_Mode.Gexbot_Api) { _gamma_feed.Snapshot_A.Status = "manual"; _gamma_feed.Snapshot_B.Status = ""; return; }
            _gamma_feed.Start();
        }

        protected override void OnDispose()
        {
            _gamma_feed.Stop();
            Flush_Data_Log();
            Flush_Poi_Log();
            Flush_Idea_Log();
            base.OnDispose();
        }

        #endregion

        // =====================================================================
        #region Data log (one row per closed 5-minute bar, to check the numbers outside ATAS)

        private string Data_Log_Path()
        {
            string folder = string.IsNullOrWhiteSpace(Data_Log_Folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MarketRead")
                : Data_Log_Folder;
            Directory.CreateDirectory(folder);
            string instrument = "chart";
            try { if (!string.IsNullOrWhiteSpace(InstrumentInfo?.Instrument)) instrument = InstrumentInfo.Instrument; } catch { }
            foreach (char bad in Path.GetInvalidFileNameChars()) instrument = instrument.Replace(bad, '_');
            return Path.Combine(folder, $"foundation_5m_{instrument}.csv");
        }

        private const string Data_Log_Header =
            "start_et,globex_day,phase,slot,open,high,low,close,volume,delta,atr,same_time_median_atr,atr_ratio,volatility,"
          + "same_time_median_volume,relative_volume,session_cvd,hour_cvd,session_poc,session_vah,session_val,hour_poc,"
          + "efficiency_60m,bars_in_window,big_buy_volume,big_sell_volume,big_buy_count,big_sell_count,stacked_buy,stacked_sell,big_trade_size,big_trade_size_adaptive";

        private void Buffer_Data_Log_Row(Five_Minute_Bar bar)
        {
            if (!Write_Data_Log) return;
            string F(decimal number) => number.ToString("0.####", CultureInfo.InvariantCulture);
            var (big_trade_size, _, is_adaptive) = _trade_sizes.Big_Trade_Size_For(bar.Globex_Day, bar.Phase);
            _log_buffer.Append(bar.Start_Et.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(',')
                .Append(bar.Globex_Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
                .Append(Market_Clock.Phase_Name(bar.Phase)).Append(',').Append(bar.Slot_Index).Append(',')
                .Append(F(bar.Open)).Append(',').Append(F(bar.High)).Append(',').Append(F(bar.Low)).Append(',').Append(F(bar.Close)).Append(',')
                .Append(F(bar.Volume)).Append(',').Append(F(bar.Delta)).Append(',')
                .Append(F(bar.Atr)).Append(',').Append(F(bar.Same_Time_Median_Atr)).Append(',').Append(F(bar.Atr_Ratio)).Append(',').Append(bar.Volatility).Append(',')
                .Append(F(bar.Same_Time_Median_Volume)).Append(',').Append(F(bar.Relative_Volume)).Append(',')
                .Append(F(bar.Session_Cvd_At_Close)).Append(',').Append(F(bar.Hour_Cvd_At_Close)).Append(',')
                .Append(F(bar.Session_Poc_At_Close)).Append(',').Append(F(bar.Session_Vah_At_Close)).Append(',').Append(F(bar.Session_Val_At_Close)).Append(',')
                .Append(F(bar.Developing_Hour_Poc_At_Close)).Append(',')
                .Append(F(bar.Efficiency_60_Minutes)).Append(',').Append(bar.Bars_In_60_Minute_Window).Append(',')
                .Append(F(bar.Big_Buy_Volume)).Append(',').Append(F(bar.Big_Sell_Volume)).Append(',')
                .Append(bar.Big_Buy_Count).Append(',').Append(bar.Big_Sell_Count).Append(',')
                .Append(bar.Stacked_Buy_Imbalances).Append(',').Append(bar.Stacked_Sell_Imbalances).Append(',')
                .Append(big_trade_size).Append(',').Append(is_adaptive ? 1 : 0)
                .Append(Environment.NewLine);
            if (_log_buffer.Length > 200_000) Flush_Data_Log();
        }

        private void Flush_Data_Log()
        {
            if (!Write_Data_Log || (_log_buffer.Length == 0 && !_log_needs_header_rewrite)) return;
            try
            {
                string path = Data_Log_Path();
                if (_log_needs_header_rewrite)
                {
                    // a full recalculation replays all loaded history, so the file is rewritten from scratch
                    File.WriteAllText(path, Data_Log_Header + Environment.NewLine);
                    _log_needs_header_rewrite = false;
                }
                File.AppendAllText(path, _log_buffer.ToString());
                _log_buffer.Clear();
                _log_status = "log: " + Path.GetFileName(path);
            }
            catch (Exception error) { _log_status = "log error: " + error.GetType().Name; }
        }

        #endregion

        // =====================================================================
        #region Points-of-interest log (every point created, judged, cleared or retired)

        private bool _poi_log_needs_header_rewrite = true;
        private readonly StringBuilder _poi_log_buffer = new StringBuilder();
        private const string Poi_Log_Header = "event,time_et,id,kind,low,high,direction,source,note,clear_reason,created_et";

        private void Buffer_Poi_Log_Row(Poi_Event poi_event)
        {
            if (!Write_Data_Log) return;
            var point = poi_event.Point;
            string F(decimal number) => number.ToString("0.##", CultureInfo.InvariantCulture);
            string Quote(string text) => "\"" + (text ?? "").Replace("\"", "'") + "\"";
            _poi_log_buffer.Append(poi_event.Event).Append(',')
                .Append(poi_event.Time_Et.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Id).Append(',').Append(point.Kind).Append(',')
                .Append(F(point.Low)).Append(',').Append(F(point.High)).Append(',').Append(point.Direction).Append(',')
                .Append(Quote(point.Source)).Append(',').Append(Quote(point.Note)).Append(',').Append(Quote(point.Clear_Reason)).Append(',')
                .Append(point.Created_Et.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                .Append(Environment.NewLine);
            if (_poi_log_buffer.Length > 200_000) Flush_Poi_Log();
        }

        private void Flush_Poi_Log()
        {
            if (!Write_Data_Log || (_poi_log_buffer.Length == 0 && !_poi_log_needs_header_rewrite)) return;
            try
            {
                string path = Data_Log_Path().Replace("foundation_5m_", "points_of_interest_");
                if (_poi_log_needs_header_rewrite)
                {
                    File.WriteAllText(path, Poi_Log_Header + Environment.NewLine);
                    _poi_log_needs_header_rewrite = false;
                }
                File.AppendAllText(path, _poi_log_buffer.ToString());
                _poi_log_buffer.Clear();
            }
            catch (Exception error) { _log_status = "points log error: " + error.GetType().Name; }
        }

        #endregion

        // =====================================================================
        #region Ideas log (one row per idea once it's resolved, missed or failed: the evidence vs outcome record)

        private bool _idea_log_needs_header_rewrite = true;
        private readonly StringBuilder _idea_log_buffer = new StringBuilder();
        private const string Idea_Log_Header =
            "created_et,phase,side,kind,zone,tier,zone_score,regime,volatility,bias,bias_agreement,location,filled,regime_note,size_tag,counter_trend_unproven,"
          + "ev_location,ev_level,ev_behavior,ev_auction,ev_room,state,entry,invalidation,risk_pts,reference_target,reference_r,max_favorable_r,hit_1r,hit_2r,hit_3r,invalidated,"
          + "case_score,f_time,f_volume,f_big,f_delta,f_cvd,f_retest,f_gamma,push_big_volume";

        private void Buffer_Idea_Log_Row(Trade_Idea idea)
        {
            if (!Write_Data_Log) return;
            string F(decimal number) => number.ToString("0.###", CultureInfo.InvariantCulture);
            string Quote(string text) => "\"" + (text ?? "").Replace("\"", "'") + "\"";
            string Has(string evidence_name) => idea.Evidence.FirstOrDefault(e => e.Name == evidence_name)?.Is_Present == true ? "1" : "0";
            var level_case = idea.From_Case;
            _idea_log_buffer.Append(idea.Created_Et.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(',')
                .Append(Market_Clock.Phase_Name(idea.Phase)).Append(',').Append(idea.Side_Text).Append(',').Append(idea.Kind).Append(',')
                .Append(Quote(idea.Zone.Label)).Append(',').Append(idea.Zone.Tier_Text).Append(',').Append(idea.Zone.Score).Append(',')
                .Append(idea.Regime).Append(',').Append(idea.Volatility).Append(',').Append(idea.Bias).Append(',').Append(Quote(idea.Bias_Agreement)).Append(',')
                .Append(idea.Location).Append(',').Append(idea.Is_Filled ? 1 : 0).Append(',').Append(Quote(idea.Regime_Note)).Append(',').Append(Quote(idea.Size_Tag)).Append(',')
                .Append(idea.Is_Counter_Trend_Unproven ? 1 : 0).Append(',')
                .Append(Has("location")).Append(',').Append(Has("level")).Append(',').Append(Has("behavior")).Append(',').Append(Has("auction")).Append(',').Append(Has("room")).Append(',')
                .Append(idea.State).Append(',').Append(idea.Entry_Bar >= 0 ? F(idea.Entry_Price) : "").Append(',').Append(F(idea.Invalidation)).Append(',')
                .Append(idea.Entry_Bar >= 0 ? F(idea.Risk_Points) : "").Append(',').Append(F(idea.Reference_Target)).Append(',').Append(F(idea.Reference_R)).Append(',')
                .Append(F(idea.Max_Favorable_R)).Append(',').Append(idea.Reached_1R ? 1 : 0).Append(',').Append(idea.Reached_2R ? 1 : 0).Append(',')
                .Append(idea.Reached_3R ? 1 : 0).Append(',').Append(idea.Invalidated ? 1 : 0).Append(',')
                .Append(F(level_case.Score)).Append(',').Append(F(level_case.F_Time)).Append(',').Append(F(level_case.F_Volume)).Append(',')
                .Append(F(level_case.F_Big)).Append(',').Append(F(level_case.F_Delta)).Append(',').Append(F(level_case.F_Cvd)).Append(',')
                .Append(F(level_case.F_Retest)).Append(',').Append(F(level_case.F_Gamma)).Append(',').Append(F(level_case.Push_Big_Volume))
                .Append(Environment.NewLine);
            if (_idea_log_buffer.Length > 200_000) Flush_Idea_Log();
        }

        private void Flush_Idea_Log()
        {
            if (!Write_Data_Log || (_idea_log_buffer.Length == 0 && !_idea_log_needs_header_rewrite)) return;
            try
            {
                string path = Data_Log_Path().Replace("foundation_5m_", "ideas_");
                if (_idea_log_needs_header_rewrite)
                {
                    File.WriteAllText(path, Idea_Log_Header + Environment.NewLine);
                    _idea_log_needs_header_rewrite = false;
                }
                File.AppendAllText(path, _idea_log_buffer.ToString());
                _idea_log_buffer.Clear();
            }
            catch (Exception error) { _log_status = "ideas log error: " + error.GetType().Name; }
        }

        #endregion

        // =====================================================================
        #region Drawing

        private static readonly Color Panel_Text = Color.FromArgb(225, 225, 230);
        private static readonly Color Muted_Color = Color.FromArgb(150, 150, 160);
        private static readonly Color Warning_Color = Color.FromArgb(240, 180, 40);
        private static readonly Color Good_Color = Color.FromArgb(0, 190, 120);

        private static Color Group_Color(string group) =>
            group == "Weekly" || group == "Prior week" ? Color.FromArgb(235, 120, 200)
            : group == "Prior day" ? Color.FromArgb(150, 150, 160)
            : group == "Session" ? Color.FromArgb(230, 170, 60)
            : group == "1H" ? Color.FromArgb(240, 210, 90)
            : group == "15m" || group == "5m" ? Color.FromArgb(150, 130, 90)
            : group == "Open" ? Color.FromArgb(70, 160, 240)
            : group == "Extreme" ? Color.FromArgb(210, 210, 215)
            : group == "4H" ? Color.FromArgb(120, 200, 200)
            : group == "Gamma" ? Color.FromArgb(170, 120, 230)
            : Color.FromArgb(120, 200, 200);

        private static int Group_Rank(string group) =>
            group == "Weekly" ? 0 : group == "Prior week" ? 1 : group == "Prior day" ? 2 : group == "Gamma" ? 3 : group == "Open" ? 4
            : group == "Extreme" ? 5 : group == "Session" ? 6 : group == "1H" ? 7 : group == "4H" ? 8 : group == "15m" ? 9 : group == "5m" ? 10 : 11;

        private void Draw_Text(RenderContext context, string text, RenderFont font, Color color, int x, int y)
        {
            var size = context.MeasureString(text, font);
            context.DrawString(text, font, color, new Rectangle(x, y, size.Width + 2, size.Height));
        }

        // ---- label placement: every chart label (levels, zones, points, boxes) checks the space already taken
        // this frame and slides up or down until it's clear; if there's no room it's left out rather than overlapped.
        private readonly List<Rectangle> _taken_label_areas = new List<Rectangle>();

        private void Start_Label_Frame()
        {
            _taken_label_areas.Clear();
            _queued_labels.Clear();
            if (_panel_area != Rectangle.Empty) _taken_label_areas.Add(_panel_area);   // never write under the panel
        }

        // labels are queued while the zones / lines / boxes are drawn, then placed on top. Labels that would overlap
        // are grouped into one ("a  |  b  |  c"), led by the most important: idea boxes, points of interest, levels, HVN / LVN
        private readonly List<(int priority, string text, RenderFont font, Color color, int x, int y)> _queued_labels = new List<(int, string, RenderFont, Color, int, int)>();

        private void Draw_Label(RenderContext context, string text, RenderFont font, Color color, int x, int preferred_y, Rectangle region, int priority = 2)
            => _queued_labels.Add((priority, text, font, color, x, preferred_y));

        private void Place_Queued_Labels(RenderContext context, Rectangle region)
        {
            // 1) labels that would print on top of each other are grouped into one label (most important first)
            var groups = new List<(Rectangle anchor, List<(int priority, string text, RenderFont font, Color color)> members)>();
            foreach (var label in _queued_labels.OrderBy(queued => queued.priority).ToList())
            {
                var size = context.MeasureString(label.text, label.font);
                var preferred_area = new Rectangle(Math.Max(region.Left, Math.Min(label.x, region.Right - size.Width - 6)), label.y, size.Width + 6, size.Height + 2);
                int group_index = groups.FindIndex(group => group.anchor.IntersectsWith(preferred_area));
                if (group_index >= 0)
                {
                    var group = groups[group_index];
                    group.members.Add((label.priority, label.text, label.font, label.color));
                    groups[group_index] = (Rectangle.Union(group.anchor, preferred_area), group.members);
                }
                else groups.Add((preferred_area, new List<(int, string, RenderFont, Color)> { (label.priority, label.text, label.font, label.color) }));
            }

            // 2) draw each group once; it only moves if it would land on the panel or another group
            foreach (var (anchor, members) in groups)
            {
                var texts = members.Select(member => member.text).Distinct().ToList();
                string text = string.Join("  |  ", texts.Take(3)) + (texts.Count > 3 ? $"  |  +{texts.Count - 3} more" : "");
                var font = members[0].font;
                var size = context.MeasureString(text, font);
                int width = size.Width + 6, height = size.Height + 2;
                int x = Math.Max(region.Left, Math.Min(anchor.X, region.Right - width));
                foreach (int step in new[] { 0, -1, 1, -2, 2 })
                {
                    int y = anchor.Y + step * height;
                    if (y < region.Top || y + height > region.Bottom - 8) continue;
                    var area = new Rectangle(x, y, width, height);
                    if (_taken_label_areas.Any(taken => taken.IntersectsWith(area))) continue;
                    _taken_label_areas.Add(area);
                    context.FillRectangle(Color.FromArgb(170, 16, 18, 24), area);   // dark backing so text reads over lines and zones
                    context.DrawString(text, font, members[0].color, new Rectangle(x + 3, y + 1, size.Width + 2, size.Height));
                    break;
                }
            }
            _queued_labels.Clear();
        }

        private string P(decimal price) => Market_Data_Foundation.Price_Text(price);

        protected override void OnRender(RenderContext context, DrawingLayouts layout)
        {
            if (ChartInfo == null || _foundation == null) return;
            var region = Container.Region;
            var font = new RenderFont("Arial", Font_Size);
            var bold_font = new RenderFont("Arial", Font_Size + 1);

            // bars are processed on ATAS's calculation thread; a list changing mid-frame just skips that frame
            try
            {
                Start_Label_Frame();
                if (Show_Nodes) Draw_Nodes(context, region, font);
                if (Show_Levels) Draw_Levels(context, region, font);
                if (Show_Points_Of_Interest) Draw_Points_Of_Interest(context, region, font);
                if (Show_Idea_Boxes) Draw_Idea_Boxes(context, region, font);
                if (Show_Regime_Strip) Draw_Regime_Strip(context, region);
                Place_Queued_Labels(context, region);

                var panel_lines = new List<(string text, Color color, bool bold)>();
                if (Show_Read_Panel) panel_lines.AddRange(Build_Read_Panel_Lines());
                if (Show_Data_Panel)
                {
                    if (panel_lines.Count > 0) panel_lines.Add(("", Muted_Color, false));
                    panel_lines.AddRange(Build_Data_Panel_Lines());
                }
                if (panel_lines.Count > 0) Draw_Panel(context, region, font, bold_font, panel_lines);
            }
            catch (InvalidOperationException) { }
        }

        private void Draw_Levels(RenderContext context, Rectangle region, RenderFont font)
        {
            int start_x = Math.Max(region.Left, ChartInfo.GetXByBar(Math.Max(_session_start_bar, FirstVisibleBarNumber)));
            int label_height = context.MeasureString("Ag", font).Height + 2;
            var visible_levels = _current_levels
                .Where(level => Show_Fast_Profile_Levels || (level.Group != "15m" && level.Group != "5m"))
                .Select(level => (level, y: ChartInfo.GetYByPrice(level.Price)))
                .Where(entry => entry.y >= region.Top && entry.y <= region.Bottom)
                .OrderBy(entry => entry.y)
                .ToList();

            // levels closer together than one label share a single label, so the names never print on top of each other
            int index = 0;
            while (index < visible_levels.Count)
            {
                var cluster = new List<(Market_Level level, int y)> { visible_levels[index] };
                while (index + cluster.Count < visible_levels.Count && visible_levels[index + cluster.Count].y - cluster[0].y < label_height)
                    cluster.Add(visible_levels[index + cluster.Count]);
                index += cluster.Count;

                foreach (var same_line in cluster.GroupBy(entry => entry.level.Price))
                {
                    var color_of_line = Group_Color(same_line.OrderBy(entry => Group_Rank(entry.level.Group)).First().level.Group);
                    context.DrawLine(new RenderPen(With_Alpha(color_of_line, 170), same_line.Count() >= 2 ? 2 : 1), start_x, same_line.First().y, region.Right, same_line.First().y);
                }
                var ordered = cluster.OrderBy(entry => Group_Rank(entry.level.Group)).ToList();
                var names = ordered.Select(entry => entry.level.Name).Distinct().ToList();
                string label = string.Join(" + ", names.Take(3)) + (names.Count > 3 ? $" +{names.Count - 3}" : "")
                             + "  " + P(ordered[0].level.Price);
                var label_size = context.MeasureString(label, font);
                Draw_Label(context, label, font, Group_Color(ordered[0].level.Group), region.Right - label_size.Width - 10, cluster[0].y - label_height, region);
            }
        }

        private List<(string text, Color color, bool bold)> Build_Data_Panel_Lines()
        {
            var lines = new List<(string text, Color color, bool bold)>();
            var foundation = _foundation;
            var last_bar = foundation.Last_Five_Minute_Bar;

            lines.Add(("DATA CHECK", Panel_Text, true));
            if (foundation.Input_Bars_Processed == 0) { lines.Add(("waiting for bars…", Muted_Color, false)); }
            else
            {
                lines.Add(($"{foundation.Last_Bar_Time_Et:ddd HH:mm} ET · Globex day {foundation.Current_Globex_Day:MMM d} · {Market_Clock.Phase_Name(foundation.Current_Phase)}"
                         + $" · {foundation.Globex_Days_Seen} days loaded", Muted_Color, false));

                // warnings first, so a bad setup is obvious
                if (_median_chart_bar_minutes > 5) lines.Add(($"! chart bars are ~{_median_chart_bar_minutes:0} min: use a 1-minute chart", Warning_Color, true));
                if (!_has_footprint_data) lines.Add(("! no footprint data: profiles are approximated from bar ranges", Warning_Color, true));
                if (foundation.Clock.Using_Fallback_Offset) lines.Add(("! Eastern time zone not found, using a fixed offset", Warning_Color, true));
                if (foundation.Globex_Days_Seen < Baseline_Sessions + 1) lines.Add(($"! load {Baseline_Sessions + 1}+ days for full baselines (have {foundation.Globex_Days_Seen})", Warning_Color, false));

                // 5-minute bar read
                if (last_bar != null)
                {
                    string volatility = last_bar.Volatility == Volatility_Tag.Unknown ? "no same-time baseline yet" : $"{last_bar.Volatility} ×{last_bar.Atr_Ratio:0.00} (median {last_bar.Same_Time_Median_Atr:0.0})";
                    string relative_volume = last_bar.Relative_Volume > 0 ? $"RV {last_bar.Relative_Volume:0.00}" : "RV –";
                    lines.Add(($"5m {last_bar.Start_Et:HH:mm}: ATR {last_bar.Atr:0.0} · {volatility} · {relative_volume}", Panel_Text, false));
                    var cutoffs = foundation.Efficiency_Cutoffs(last_bar.Phase, last_bar.Globex_Day);
                    string efficiency = last_bar.Efficiency_60_Minutes >= 0 ? $"{last_bar.Efficiency_60_Minutes:0.00}" : $"– ({last_bar.Bars_In_60_Minute_Window}/12 bars)";
                    lines.Add(($"Efficiency 60m {efficiency} · cutoffs chop <{cutoffs.chop_below:0.00} trend >{cutoffs.trend_above:0.00} "
                             + (cutoffs.is_adaptive ? $"({Market_Clock.Phase_Name(last_bar.Phase)}'s own)" : $"(fixed, {cutoffs.sessions_used}/{Baseline_Sessions} sessions)"), Panel_Text, false));
                    lines.Add(($"Last 5m: big buys {last_bar.Big_Buy_Volume:0} ({last_bar.Big_Buy_Count}) · big sells {last_bar.Big_Sell_Volume:0} ({last_bar.Big_Sell_Count}) · stacked imb. {last_bar.Stacked_Buy_Imbalances} buy / {last_bar.Stacked_Sell_Imbalances} sell", Muted_Color, false));
                }
                lines.Add(($"CVD session {foundation.Session_Cvd:+0;-0;0} · this hour {foundation.Hour_Cvd:+0;-0;0}", Panel_Text, false));

                // profiles
                string Value_Text(Volume_Profile profile) =>
                    profile == null || !profile.Has_Bars ? "–" : $"POC {P(profile.Poc)}  VA {P(profile.Val)}–{P(profile.Vah)}  H/L {P(profile.High)}/{P(profile.Low)}";
                lines.Add(($"Weekly      {Value_Text(foundation.Weekly_Profile)}", Group_Color("Weekly"), false));
                lines.Add(($"Prior week  {Value_Text(foundation.Prior_Week_Profile)}", Group_Color("Weekly"), false));
                lines.Add(($"Prior day   {Value_Text(foundation.Prior_Day_Profile)}", Group_Color("Prior day"), false));
                lines.Add(($"Session     {Value_Text(foundation.Session_Profile)}", Group_Color("Session"), false));
                foreach (var hour in foundation.Completed_Hour_Profiles)
                    lines.Add(($"{hour.Label,-11} {Value_Text(hour)}", Group_Color("1H"), false));
                lines.Add(($"1H now      {Value_Text(foundation.Developing_Hour_Profile)}", Group_Color("1H"), false));
                var last_fifteen = foundation.Completed_Fifteen_Minute_Profiles.LastOrDefault();
                if (last_fifteen != null) lines.Add(($"{last_fifteen.Label,-11} {Value_Text(last_fifteen)}", Group_Color("15m"), false));
                var last_five = foundation.Completed_Five_Minute_Profiles.LastOrDefault();
                if (last_five != null) lines.Add(($"{last_five.Label,-11} {Value_Text(last_five)}", Group_Color("5m"), false));

                // opens and extremes
                string opens = string.Join(" · ", foundation.Opens_Today.Select(open => $"{open.Key.Replace(" open", "")} {P(open.Value)}"));
                lines.Add(($"Opens: {(opens == "" ? "–" : opens)} · week {P(foundation.Weekly_Open)}", Group_Color("Open"), false));
                string asia_range = foundation.Has_Asia_Range ? $"Asia {P(foundation.Asia_High)}/{P(foundation.Asia_Low)}" : "Asia –";
                string four_hour = foundation.Has_Completed_Four_Hour_Range ? $"4H mid {P(foundation.Last_Four_Hour_Midpoint)} ({foundation.Last_Four_Hour_Start_Et:HH:mm} block)" : "4H mid –";
                lines.Add(($"{asia_range} · {four_hour}", Group_Color("Extreme"), false));

                // big-trade sizes per phase for today
                var size_parts = new List<string>();
                foreach (Session_Phase phase in Enum.GetValues(typeof(Session_Phase)))
                {
                    var (size, sessions_used, is_adaptive) = _trade_sizes.Big_Trade_Size_For(foundation.Current_Globex_Day, phase);
                    size_parts.Add($"{Market_Clock.Phase_Name(phase)} {size}{(is_adaptive ? "" : $"* ({sessions_used}/{Baseline_Sessions})")}");
                }
                lines.Add(($"Big trade size: {string.Join(" · ", size_parts)}", Panel_Text, false));
                lines.Add((_trades_loaded > 0 ? $"   * = fixed fallback · {_trades_loaded:N0} trades loaded" : "   * = fixed fallback · trade history not loaded yet",
                    Muted_Color, false));
            }

            // gamma
            if (Gex_Mode == Gex_Source_Mode.Gexbot_Api)
            {
                string gex_line = $"GEX {Gexbot_Feed.Short_Ticker(Gex_Ticker_A)}: {_gamma_feed.Snapshot_A.Status}";
                if (Gex_Use_Ticker_B) gex_line += $" · {Gexbot_Feed.Short_Ticker(Gex_Ticker_B)}: {_gamma_feed.Snapshot_B.Status}";
                lines.Add((gex_line, _gamma_feed.Snapshot_A.Status == "ok" ? Good_Color : Muted_Color, false));
            }
            else lines.Add(("GEX: manual levels only", Muted_Color, false));
            int gamma_level_count = _current_levels.Count(level => level.Group == "Gamma");
            lines.Add(($"{_current_levels.Count} levels ({gamma_level_count} gamma)" + (_log_status != "" ? " · " + _log_status : ""), Muted_Color, false));
            return lines;
        }

        // panel position is saved with the chart (hidden settings); it's clamped on screen every frame
        private Rectangle _panel_area = Rectangle.Empty, _panel_header_area = Rectangle.Empty;
        private bool _dragging_panel, _panel_was_dragged;
        private Point _drag_start_mouse;
        private int _drag_start_offset_x, _drag_start_offset_y;
        private Rectangle _last_region = Rectangle.Empty;

        private void Draw_Panel(RenderContext context, Rectangle region, RenderFont font, RenderFont bold_font, List<(string text, Color color, bool bold)> lines)
        {
            _last_region = region;
            if (Panel_Collapsed && lines.Count > 0) lines = new List<(string text, Color color, bool bold)> { Collapsed_Line() };
            int padding = 8, line_gap = 3, width = 0, height = padding * 2, header_height = 0;
            for (int k = 0; k < lines.Count; k++)
            {
                var size = context.MeasureString(lines[k].text == "" ? " " : lines[k].text, lines[k].bold ? bold_font : font);
                width = Math.Max(width, size.Width);
                height += size.Height + line_gap;
                if (k == 0) header_height = padding + size.Height + line_gap;
            }
            width += padding * 2 + 4;
            width = Math.Min(width, Math.Max(100, region.Width - 4));
            int x = region.Left + Panel_Offset_X, y = region.Top + Panel_Offset_Y;
            x = Math.Max(region.Left, Math.Min(x, region.Right - width));
            y = Math.Max(region.Top, Math.Min(y, region.Bottom - height));
            _panel_area = new Rectangle(x, y, width, height);
            _panel_header_area = new Rectangle(x, y, width, Math.Max(header_height, 14));

            int alpha = (int)Math.Round(255 * Math.Max(20, Math.Min(100, Panel_Opacity_Percent)) / 100.0);
            context.FillRectangle(Color.FromArgb(alpha, 20, 22, 28), _panel_area);
            context.DrawRectangle(new RenderPen(Color.FromArgb(90, 120, 120, 135)), _panel_area);
            int text_y = y + padding;
            foreach (var line in lines)
            {
                var line_font = line.bold ? bold_font : font;
                if (line.text != "") Draw_Text(context, line.text, line_font, line.color, x + padding, text_y);
                text_y += context.MeasureString(line.text == "" ? " " : line.text, line_font).Height + line_gap;
            }
            string toggle = Panel_Collapsed ? "▸" : "▾";
            Draw_Text(context, toggle, font, Muted_Color, x + width - 14, y + 3);
        }

        // drag the header to move the panel; click it (without dragging) to collapse / expand
        public override bool ProcessMouseDown(RenderControlMouseEventArgs e)
        {
            if (e.Button != RenderControlMouseButtons.Left || !_panel_header_area.Contains(e.Location)) return false;
            _dragging_panel = true;
            _panel_was_dragged = false;
            _drag_start_mouse = e.Location;
            _drag_start_offset_x = _panel_area.X - _last_region.Left;
            _drag_start_offset_y = _panel_area.Y - _last_region.Top;
            return true;
        }

        public override bool ProcessMouseMove(RenderControlMouseEventArgs e)
        {
            if (!_dragging_panel) return false;
            int moved_x = e.Location.X - _drag_start_mouse.X, moved_y = e.Location.Y - _drag_start_mouse.Y;
            if (Math.Abs(moved_x) + Math.Abs(moved_y) > 3) _panel_was_dragged = true;
            Panel_Offset_X = Math.Max(0, _drag_start_offset_x + moved_x);
            Panel_Offset_Y = Math.Max(0, _drag_start_offset_y + moved_y);
            return true;
        }

        public override bool ProcessMouseUp(RenderControlMouseEventArgs e)
        {
            if (!_dragging_panel) return false;
            _dragging_panel = false;
            if (!_panel_was_dragged) Panel_Collapsed = !Panel_Collapsed;
            return true;
        }

        #endregion

        // =====================================================================
        #region Drawing: piece 2 (nodes, points of interest, read panel)

        private static readonly Color Hvn_Color = Color.FromArgb(230, 190, 80);
        private static readonly Color Lvn_Color = Color.FromArgb(90, 200, 230);
        private static readonly Color Above_Value_Color = Color.FromArgb(0, 190, 120);
        private static readonly Color Below_Value_Color = Color.FromArgb(235, 90, 70);

        private static Color With_Alpha(Color color, int alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

        private static Color Poi_Color(Point_Of_Interest point) =>
            point.Kind == Poi_Kind.Poor_High || point.Kind == Poi_Kind.Poor_Low ? Color.FromArgb(255, 140, 60)
            : point.Kind == Poi_Kind.Single_Prints ? Color.FromArgb(200, 120, 255)
            : point.Kind == Poi_Kind.Naked_Poc ? Color.FromArgb(255, 220, 90)
            : point.Direction > 0 ? Color.FromArgb(0, 200, 140)
            : point.Direction < 0 ? Color.FromArgb(240, 90, 90)
            : Color.FromArgb(200, 200, 200);

        private (int top, int bottom) Zone_Y(decimal low, decimal high)
        {
            int y_high = ChartInfo.GetYByPrice(high), y_low = ChartInfo.GetYByPrice(low);
            int top = Math.Min(y_high, y_low), bottom = Math.Max(y_high, y_low);
            if (bottom - top < 2) { top -= 1; bottom += 1; }
            return (top, bottom);
        }

        private void Draw_Nodes(RenderContext context, Rectangle region, RenderFont font)
        {
            if (_engine == null) return;
            int start_x = Math.Max(region.Left, ChartInfo.GetXByBar(Math.Max(_session_start_bar, FirstVisibleBarNumber)));
            foreach (var node in _engine.Nodes)
            {
                var (top, bottom) = Zone_Y(node.Low, node.High);
                if (bottom < region.Top || top > region.Bottom) continue;
                var color = node.Kind == Node_Kind.Hvn ? Hvn_Color : Lvn_Color;
                context.FillRectangle(With_Alpha(color, node.Kind == Node_Kind.Hvn ? 28 : 40), new Rectangle(start_x, top, Math.Max(1, region.Right - start_x), bottom - top));
                string label = node.Label;
                var label_size = context.MeasureString(label, font);
                Draw_Label(context, label, font, With_Alpha(color, 220), start_x + 4, top + 1, region, priority: 3);
            }
        }

        private List<Point_Of_Interest> Points_To_Draw()
        {
            var tracker = _engine.Points_Of_Interest;
            decimal price = _foundation.Last_Close;
            var points = tracker.Nearest_Above(price, Poi_Shown_Per_Side)
                .Concat(tracker.Nearest_Below(price, Poi_Shown_Per_Side))
                .Concat(tracker.Points_At(price, Math.Max(_current_location.Edge_Tolerance, InstrumentInfo?.TickSize ?? 0.25m)));
            return points.GroupBy(point => (point.Kind, point.Low, point.High)).Select(group => group.First()).ToList();
        }

        private void Draw_Points_Of_Interest(RenderContext context, Rectangle region, RenderFont font)
        {
            if (_engine == null || _foundation.Last_Close <= 0) return;
            foreach (var point in Points_To_Draw())
            {
                var (top, bottom) = Zone_Y(point.Low, point.High);
                if (bottom < region.Top || top > region.Bottom) continue;
                int start_bar = point.Created_Chart_Bar >= 0 ? point.Created_Chart_Bar : _session_start_bar;
                int start_x = Math.Max(region.Left, ChartInfo.GetXByBar(Math.Max(start_bar, FirstVisibleBarNumber)));
                var color = Poi_Color(point);
                if (point.Low == point.High) context.DrawLine(new RenderPen(color, 2), start_x, top + 1, region.Right, top + 1);
                else
                {
                    context.FillRectangle(With_Alpha(color, point.Is_Developing ? 25 : 45), new Rectangle(start_x, top, Math.Max(1, region.Right - start_x), bottom - top));
                    context.DrawLine(new RenderPen(With_Alpha(color, 160), 1), start_x, top, region.Right, top);
                    context.DrawLine(new RenderPen(With_Alpha(color, 160), 1), start_x, bottom, region.Right, bottom);
                }
                string label = point.Label + "  " + point.Price_Text;
                var label_size = context.MeasureString(label, font);
                Draw_Label(context, label, font, color, Math.Max(start_x + 4, region.Right - label_size.Width - 260), top - label_size.Height - 2, region, priority: 1);
            }
        }

        private static IEnumerable<string> Wrap(string text, int max_characters)
        {
            var words = (text ?? "").Split(' ');
            var line = new StringBuilder();
            foreach (var word in words)
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > max_characters) { yield return line.ToString(); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            if (line.Length > 0) yield return line.ToString();
        }

        private string Distance_Text(Point_Of_Interest point, decimal price)
        {
            decimal distance = point.Distance_From(price);
            return distance == 0 ? "here" : (point.Low > price ? "+" : "-") + distance.ToString("0.#", CultureInfo.InvariantCulture) + " pts";
        }

        private static Color Regime_Color(Market_Regime regime) =>
            regime == Market_Regime.Trend ? Color.FromArgb(0, 190, 120)
            : regime == Market_Regime.Range ? Color.FromArgb(70, 150, 240)
            : regime == Market_Regime.Chop ? Color.FromArgb(150, 150, 160)
            : regime == Market_Regime.Unclear ? Color.FromArgb(240, 180, 40)
            : Color.FromArgb(200, 200, 205);

        private static Color Bias_Color(Bias bias) => bias == Bias.Long ? Above_Value_Color : bias == Bias.Short ? Below_Value_Color : Muted_Color;

        private string Money(decimal points) => (points * Point_Value_Dollars).ToString("$0", CultureInfo.InvariantCulture);

        private (string text, Color color, bool bold) Collapsed_Line()
        {
            if (_engine == null) return ("MARKET READ", Muted_Color, true);
            var regime = _engine.Regime;
            var direction = _engine.Direction;
            var idea = _engine.Ideas.Current_Idea();
            string idea_text = idea != null && idea.Is_Filled && idea.Is_Open ? $"{idea.Side_Text} {idea.Kind} at {P(idea.Zone.Price)}" : "none";
            return ($"{regime.Regime_Text} · {direction.Bias_Text} · {_current_location.Tag_Text.ToLowerInvariant()} · Idea: {idea_text}", Regime_Color(regime.Regime), true);
        }

        private List<(string text, Color color, bool bold)> Build_Read_Panel_Lines()
        {
            var lines = new List<(string text, Color color, bool bold)>();
            if (_engine == null || _foundation.Input_Bars_Processed == 0) { lines.Add(("MARKET READ · waiting for bars…", Muted_Color, true)); return lines; }
            var location = _current_location;
            var regime = _engine.Regime;
            var direction = _engine.Direction;
            decimal price = _foundation.Last_Close;
            var tracker = _engine.Points_Of_Interest;

            lines.Add(($"MARKET READ · {Market_Clock.Phase_Name(_foundation.Current_Phase)} · {_foundation.Last_Bar_Time_Et:ddd HH:mm} ET", Muted_Color, false));

            // 1) what kind of market
            string hold_text = regime.Regime == Market_Regime.Forming ? $"({regime.Forming_Reason})"
                             : regime.Regime == Market_Regime.Unclear && regime.Pending_Closes > 0 ? $"({regime.Candidate.ToString().ToLowerInvariant()} pending {regime.Pending_Closes}/{Regime_Hold_Closes})"
                             : $"(held {regime.Held_Closes} bars)";
            lines.Add(($"{regime.Regime_Text} · {regime.Volatility}   {hold_text}", Regime_Color(regime.Regime), true));
            string measures = string.Join(" · ", regime.Measures.Where(m => m.Is_Measured).Select(m => m.Value_Text));
            foreach (var wrapped in Wrap(measures, 100)) lines.Add(("  " + wrapped, Muted_Color, false));
            if (regime.Regime == Market_Regime.Unclear && regime.Pending_Closes == 0)
                foreach (var wrapped in Wrap("split: " + regime.Disagreement_Text, 100)) lines.Add(("  " + wrapped, Muted_Color, false));

            // 2) which way
            string prior_move = direction.Prior_Move_Text != "" ? " · " + direction.Prior_Move_Text : "";
            var bias_lines = Wrap($"Bias: {direction.Bias_Text} · {direction.Agreement_Text}{prior_move}", 100).ToList();
            for (int k = 0; k < bias_lines.Count; k++) lines.Add(((k == 0 ? "" : "  ") + bias_lines[k], Bias_Color(direction.Bias), k == 0));
            if (direction.Flip_Text != "") lines.Add((direction.Flip_Text, Panel_Text, false));

            // 3) where price is against value
            var tag_color = location.Location == Price_Location.Out_Of_Value_Above ? Above_Value_Color
                          : location.Location == Price_Location.Out_Of_Value_Below ? Below_Value_Color
                          : location.Location == Price_Location.At_Lvn ? Lvn_Color
                          : location.Location == Price_Location.In_Value ? Muted_Color : Warning_Color;
            string value_text = location.Vah > 0 ? $"   {location.Value_Reference} {P(location.Val)}–{P(location.Vah)} · POC {P(location.Poc)}" : "";
            lines.Add((location.Tag_Text + value_text, tag_color, true));
            foreach (var wrapped in Wrap(location.Look_For_Text, 100)) lines.Add(("  " + wrapped, Panel_Text, false));

            // 4) where the idea is
            var idea = _engine.Ideas.Current_Idea();
            if (idea != null && idea.Is_Filled && idea.Is_Open)
            {
                var idea_color = idea.Direction > 0 ? Above_Value_Color : Below_Value_Color;
                string state = idea.State == "live" ? "LIVE" : $"waiting for the pullback ({idea.Pullback_Bars_Waited}/{Pullback_Wait_Bars})";
                string counter = idea.Is_Counter_Trend_Unproven ? " · counter-trend, unproven" : "";
                lines.Add(($"IDEA: {idea.Side_Text} {idea.Kind} at {idea.Zone.Tier_Text} {idea.Zone.Label} {P(idea.Zone.Price)} · {state} · {idea.Size_Tag}{counter}", idea_color, true));
                decimal entry = idea.State == "live" ? idea.Entry_Price : idea.Verdict_Close;
                decimal stop_points = Math.Abs(entry - idea.Invalidation);
                string target = Show_Reference_Target && idea.Reference_Target > 0 ? $" · ref {idea.Reference_Target_Label} {P(idea.Reference_Target)} (≈{idea.Reference_R:0.0}R)" : "";
                string best = idea.State == "live" ? $" · best {idea.Max_Favorable_R:0.0}R" : "";
                lines.Add(($"  {(idea.State == "live" ? "Entry" : "From")} {P(entry)} · invalidation {P(idea.Invalidation)} · stop {stop_points:0.##} pts ({Money(stop_points)} / 1 MNQ){target}{best}", Panel_Text, false));
                lines.Add(("  " + idea.Evidence_Text, Panel_Text, false));
                var missing = idea.Evidence.Where(item => !item.Is_Present).Select(item => $"{item.Name}: {item.Detail}").ToList();
                if (missing.Count > 0) foreach (var wrapped in Wrap("  missing → " + string.Join(" · ", missing), 100)) lines.Add((wrapped, Muted_Color, false));
            }
            else
            {
                var nearest_a_above = _engine.Nearest_Zone(1, Zone_Tier.A);
                var nearest_a_below = _engine.Nearest_Zone(-1, Zone_Tier.A);
                var nearest_a = new[] { nearest_a_above, nearest_a_below }.Where(z => z != null).OrderBy(z => Math.Abs(z.Price - price)).FirstOrDefault();
                string where = location.Location == Price_Location.In_Value ? "none in the middle of value" : "none";
                string nearest_text = nearest_a != null ? $" · nearest A zone {P(nearest_a.Price)} ({nearest_a.Label})" : "";
                string size_text = regime.Regime == Market_Regime.Chop ? " · chop, size down" : regime.Regime == Market_Regime.Unclear ? " · unclear, size down"
                                 : regime.Regime == Market_Regime.Forming ? " · wait for the read" : "";
                lines.Add(($"Idea: {where}{nearest_text}{size_text}", Muted_Color, true));
                var open_case = _engine.Acceptance_Denial.Open_Cases.OrderByDescending(c => Math.Abs(c.Score)).FirstOrDefault();
                if (open_case != null)
                {
                    string leaning = open_case.Score >= 15 ? "leaning acceptance" : open_case.Score <= -15 ? "leaning denial" : "testing";
                    lines.Add(($"  Testing {open_case.Tier} {open_case.Zone_Label} {P(open_case.Level_Price)}: {leaning} ({(open_case.Push_Direction > 0 ? "push up" : "push down")}, bar {open_case.Bars_In_Case}/{_engine.Settings.Verdict_Window_Bars})", Panel_Text, false));
                }
                foreach (var wrapped in Wrap(_engine.Next_Setup_Text(), 100)) lines.Add(("  " + wrapped, Muted_Color, false));
            }
            string missed = _engine.Ideas.Missed_Text(_foundation.Last_Bar_Time_Et);
            if (missed != "") lines.Add((missed, Warning_Color, false));

            // 5) points of interest
            decimal at_tolerance = Math.Max(location.Edge_Tolerance, InstrumentInfo?.TickSize ?? 0.25m);
            foreach (var point in tracker.Points_At(price, at_tolerance).Take(2))
                lines.Add(($"AT {point.Kind_Text} ({point.Source}) {point.Price_Text}: {Points_Of_Interest_Tracker.What_To_Watch(point)}", Poi_Color(point), true));
            var above = tracker.Nearest_Above(price, 2);
            var below = tracker.Nearest_Below(price, 2);
            lines.Add(("Above: " + (above.Count == 0 ? "–" : string.Join("  ·  ", above.Select(point => $"{point.Label} {point.Price_Text} ({Distance_Text(point, price)})"))), Panel_Text, false));
            lines.Add(("Below: " + (below.Count == 0 ? "–" : string.Join("  ·  ", below.Select(point => $"{point.Label} {point.Price_Text} ({Distance_Text(point, price)})"))), Panel_Text, false));

            // 6) background
            var last_bar = _foundation.Last_Five_Minute_Bar;
            if (last_bar != null)
                lines.Add(($"RV {(last_bar.Relative_Volume > 0 ? last_bar.Relative_Volume.ToString("0.0", CultureInfo.InvariantCulture) : "–")} · ATR {last_bar.Atr:0.0} · CVD {_foundation.Session_Cvd:+0;-0;0} · {tracker.Active_Points.Count} points logged", Muted_Color, false));
            string results = Idea_Tracker.Results_Text(_engine.Ideas.Ideas);
            if (results != "") foreach (var wrapped in Wrap(results, 100)) lines.Add((wrapped, Muted_Color, false));
            if (_median_chart_bar_minutes > 5) lines.Add(($"! chart bars are ~{_median_chart_bar_minutes:0} min: use a 1-minute chart", Warning_Color, true));
            if (!_has_footprint_data) lines.Add(("! no footprint data: nodes, delta zones and absorption are approximate", Warning_Color, false));
            if (_foundation.Globex_Days_Seen < Baseline_Sessions + 1) lines.Add(($"! {_foundation.Globex_Days_Seen} days loaded: load {Baseline_Sessions + 1}+ for the adaptive thresholds", Warning_Color, false));
            return lines;
        }

        private void Draw_Dashed_Rectangle(RenderContext context, Color color, Rectangle box)
        {
            var pen = new RenderPen(color, 1);
            for (int x = box.Left; x < box.Right; x += 8)
            {
                context.DrawLine(pen, x, box.Top, Math.Min(x + 4, box.Right), box.Top);
                context.DrawLine(pen, x, box.Bottom, Math.Min(x + 4, box.Right), box.Bottom);
            }
            for (int y = box.Top; y < box.Bottom; y += 8)
            {
                context.DrawLine(pen, box.Left, y, box.Left, Math.Min(y + 4, box.Bottom));
                context.DrawLine(pen, box.Right, y, box.Right, Math.Min(y + 4, box.Bottom));
            }
        }

        private void Draw_Idea_Boxes(RenderContext context, Rectangle region, RenderFont font)
        {
            if (_engine == null) return;
            int last_visible_bar = LastVisibleBarNumber;
            var ideas = _engine.Ideas.Ideas;
            var outline_ideas_to_show = new HashSet<int>(ideas.Where(i => !i.Is_Filled && i.Is_Open).Select(i => i.Id).TakeLast(3));
            foreach (var idea in ideas)
            {
                bool show_as_filled = idea.Is_Filled;
                if (!show_as_filled && (!Show_Outline_Boxes || !outline_ideas_to_show.Contains(idea.Id))) continue;
                int end_bar = idea.Resolved_Bar >= 0 ? idea.Resolved_Bar : last_visible_bar;
                if (end_bar < FirstVisibleBarNumber || idea.Created_Bar > last_visible_bar) continue;
                int x_start = Math.Max(region.Left, ChartInfo.GetXByBar(Math.Max(idea.Created_Bar, FirstVisibleBarNumber)));
                int x_end = Math.Min(region.Right, ChartInfo.GetXByBar(Math.Min(end_bar, last_visible_bar)) + 4);
                var (top, bottom) = Zone_Y(idea.Box_Low, idea.Box_High);
                if (bottom < region.Top || top > region.Bottom || x_end <= x_start) continue;
                var box = new Rectangle(x_start, top, Math.Max(4, x_end - x_start), Math.Max(3, bottom - top));
                var color = idea.Direction > 0 ? Above_Value_Color : Below_Value_Color;
                bool finished_badly = idea.State == "missed" || idea.State == "failed-before-entry" || (idea.State == "resolved" && !idea.Reached_1R);

                if (show_as_filled) context.FillRectangle(With_Alpha(color, finished_badly ? 30 : 70), box);
                if (idea.Is_Counter_Trend_Unproven || !show_as_filled) Draw_Dashed_Rectangle(context, With_Alpha(color, 200), box);
                else context.DrawRectangle(new RenderPen(With_Alpha(color, 220), 1), box);

                // invalidation and reference target while the idea is open or recent
                if (idea.Is_Open || idea.Resolved_Bar >= last_visible_bar - 30)
                {
                    int y_invalidation = ChartInfo.GetYByPrice(idea.Invalidation);
                    context.DrawLine(new RenderPen(Muted_Color, 1), x_start, y_invalidation, x_end, y_invalidation);
                    if (Show_Reference_Target && idea.Reference_Target > 0 && show_as_filled)
                    {
                        int y_target = ChartInfo.GetYByPrice(idea.Reference_Target);
                        context.DrawLine(new RenderPen(With_Alpha(color, 140), 1), x_start, y_target, x_end, y_target);
                    }
                }
                string label = $"{(idea.Direction > 0 ? "▲" : "▼")} {idea.Kind} · {idea.Zone.Tier_Text} · {(show_as_filled ? idea.Size_Tag : idea.Regime_Note)}"
                             + (idea.Is_Counter_Trend_Unproven ? " · counter-trend, unproven" : "")
                             + (idea.State == "missed" ? " · missed" : idea.State == "resolved" ? $" · {idea.Max_Favorable_R:0.0}R{(idea.Invalidated ? " (stopped)" : "")}" : "");
                var label_size = context.MeasureString(label, font);
                int label_y = idea.Direction > 0 ? box.Bottom + 1 : box.Top - label_size.Height - 1;
                if (show_as_filled || idea.Is_Open) Draw_Label(context, label, font, color, x_start + 2, label_y, region, priority: idea.Is_Open ? 0 : 1);
            }
        }

        private void Draw_Regime_Strip(RenderContext context, Rectangle region)
        {
            if (_engine == null) return;
            const int strip_height = 5;
            int strip_top = region.Bottom - strip_height - 1;
            var history = _engine.Regime_History;
            for (int k = 0; k < history.Count; k++)
            {
                var entry = history[k];
                int segment_start_bar = k > 0 ? history[k - 1].Chart_Bar_Index + 1 : entry.Chart_Bar_Index - 4;
                int segment_end_bar = entry.Chart_Bar_Index;
                if (segment_end_bar < FirstVisibleBarNumber || segment_start_bar > LastVisibleBarNumber) continue;
                int x_start = Math.Max(region.Left, ChartInfo.GetXByBar(Math.Max(segment_start_bar, FirstVisibleBarNumber)));
                int x_end = Math.Min(region.Right, ChartInfo.GetXByBar(Math.Min(segment_end_bar, LastVisibleBarNumber)) + 2);
                if (x_end <= x_start) continue;
                var segment = new Rectangle(x_start, strip_top, x_end - x_start, strip_height);
                var color = Regime_Color(entry.Regime);
                if (entry.Regime == Market_Regime.Forming) context.DrawRectangle(new RenderPen(With_Alpha(color, 160), 1), segment);
                else context.FillRectangle(With_Alpha(color, 200), segment);
            }
        }

        #endregion
    }
}
