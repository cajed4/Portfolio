// Range Forecast - ATAS X indicator (display + logging only, no orders, no direction). Run it on a 1-minute NQ/MNQ chart.
//
// Forecasts how far price is likely to travel in the NEXT 60 MINUTES (the "best move": farthest distance from now,
// in either direction) using one input: how much price moved in the last 30 minutes (sum of every 1-minute close-to-close
// move) divided by daily ATR(14). Lookup table from the 2020-2026 study (built 2020-23, tested 2024-26:
// Spearman 0.77 Asia / 0.66 NY, coverage of the 25/50/75/90% lines held within ~3 points).
//
// It says nothing about direction. It tells you whether your target fits this hour.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ATAS.Indicators;
using OFT.Rendering.Context;
using OFT.Rendering.Tools;

namespace CustomIndicators
{
    [DisplayName("Range Forecast")]
    public class RangeForecast : Indicator
    {
        // ------------------------------------------------------------------ settings
        [Display(Name = "Your target (points, 0 = off)", GroupName = "01. Targets", Order = 1), Range(0, 1000)]
        public decimal My_Target_Points { get; set; } = 40m;

        [Display(Name = "Asia targets to show (comma separated)", GroupName = "01. Targets", Order = 2)]
        public string Asia_Target_List { get; set; } = "20,30,40,50";

        [Display(Name = "NY targets to show (comma separated)", GroupName = "01. Targets", Order = 3)]
        public string New_York_Target_List { get; set; } = "30,40,50,100";

        [Display(Name = "New York window on", GroupName = "02. Windows (ET)", Order = 1)]
        public bool New_York_Window_On { get; set; } = true;

        [Display(Name = "New York start (HHmm)", GroupName = "02. Windows (ET)", Order = 2), Range(0, 2359)]
        public int New_York_Window_Start { get; set; } = 800;

        [Display(Name = "New York end (HHmm)", GroupName = "02. Windows (ET)", Order = 3), Range(0, 2359)]
        public int New_York_Window_End { get; set; } = 1100;

        [Display(Name = "Asia window on", GroupName = "02. Windows (ET)", Order = 4)]
        public bool Asia_Window_On { get; set; } = true;

        [Display(Name = "Asia start (HHmm)", GroupName = "02. Windows (ET)", Order = 5), Range(0, 2359)]
        public int Asia_Window_Start { get; set; } = 2000;

        [Display(Name = "Asia end (HHmm)", GroupName = "02. Windows (ET)", Order = 6), Range(0, 2359)]
        public int Asia_Window_End { get; set; } = 2230;

        [Display(Name = "Hide panel outside windows", GroupName = "02. Windows (ET)", Order = 7)]
        public bool Hide_Outside_Windows { get; set; } = false;

        [Display(Name = "UTC offset if time zone lookup fails", GroupName = "02. Windows (ET)", Order = 8), Range(-12, 14)]
        public int Fallback_Utc_Offset_Hours { get; set; } = -5;

        [Display(Name = "ATR length (days)", GroupName = "03. Inputs", Order = 1), Range(2, 50)]
        public int Atr_Days { get; set; } = 14;

        [Display(Name = "Manual daily ATR (points, 0 = auto from daily candles)", GroupName = "03. Inputs", Order = 3), Range(0, 10000)]
        public decimal Manual_Atr_Points { get; set; } = 0m;

        [Display(Name = "Movement lookback (bars)", GroupName = "03. Inputs", Order = 2), Range(5, 120)]
        public int Movement_Lookback_Bars { get; set; } = 30;

        [Display(Name = "Show band on chart", GroupName = "04. Display", Order = 1)]
        public bool Show_Band { get; set; } = true;

        [Display(Name = "Show panel", GroupName = "04. Display", Order = 2)]
        public bool Show_Panel { get; set; } = true;

        [Display(Name = "Font size", GroupName = "04. Display", Order = 3), Range(7, 24)]
        public int Font_Size { get; set; } = 11;

        public enum Range_Panel_Corner { Top_Left, Top_Right, Bottom_Left, Bottom_Right }

        [Display(Name = "Panel corner", GroupName = "04. Display", Order = 4)]
        public Range_Panel_Corner Panel_Corner { get; set; } = Range_Panel_Corner.Bottom_Right;

        [Display(Name = "Panel offset X (px, set by dragging)", GroupName = "04. Display", Order = 5)]
        public int Panel_Offset_X { get; set; } = 0;

        [Display(Name = "Panel offset Y (px, set by dragging)", GroupName = "04. Display", Order = 6)]
        public int Panel_Offset_Y { get; set; } = 0;

        [Display(Name = "Write forecast log", GroupName = "05. Logging", Order = 1)]
        public bool Write_Log { get; set; } = true;

        [Display(Name = "Coverage check: last N forecasts", GroupName = "05. Logging", Order = 2), Range(10, 500)]
        public int Coverage_Window { get; set; } = 60;

        // ------------------------------------------------------------------ lookup tables (next-60-min best move / ATR)
        // rows = bins of (last-30-min movement / ATR); columns = p10..p90
        private static readonly double[] Asia_Bin_Upper = { 0.1248, 0.1475, 0.1672, 0.1868, 0.2090, 0.2331, 0.2647, 0.3108, 0.3888, double.MaxValue };
        private static readonly double[,] Asia_Deciles =
        {
            { 0.0241, 0.0287, 0.0331, 0.0382, 0.0436, 0.0512, 0.0604, 0.0715, 0.0921 },
            { 0.0279, 0.0346, 0.0401, 0.0462, 0.0518, 0.0586, 0.0681, 0.0847, 0.1078 },
            { 0.0323, 0.0389, 0.0446, 0.0503, 0.0566, 0.0638, 0.0750, 0.0882, 0.1217 },
            { 0.0352, 0.0429, 0.0501, 0.0578, 0.0650, 0.0734, 0.0838, 0.0975, 0.1290 },
            { 0.0381, 0.0445, 0.0527, 0.0597, 0.0683, 0.0756, 0.0892, 0.1062, 0.1345 },
            { 0.0417, 0.0510, 0.0604, 0.0678, 0.0765, 0.0871, 0.0997, 0.1151, 0.1454 },
            { 0.0433, 0.0541, 0.0646, 0.0720, 0.0817, 0.0952, 0.1088, 0.1318, 0.1591 },
            { 0.0504, 0.0640, 0.0726, 0.0821, 0.0927, 0.1053, 0.1208, 0.1419, 0.1783 },
            { 0.0593, 0.0709, 0.0835, 0.0947, 0.1071, 0.1238, 0.1404, 0.1691, 0.2075 },
            { 0.0756, 0.0983, 0.1145, 0.1322, 0.1524, 0.1742, 0.2014, 0.2392, 0.3066 },
        };
        private static readonly double[] New_York_Bin_Upper = { 0.5173, 0.6088, 0.6829, 0.7492, 0.8212, 0.8939, 0.9842, 1.0990, 1.2863, double.MaxValue };
        private static readonly double[,] New_York_Deciles =
        {
            { 0.0858, 0.0993, 0.1121, 0.1267, 0.1456, 0.1624, 0.1857, 0.2153, 0.2680 },
            { 0.1021, 0.1207, 0.1401, 0.1607, 0.1766, 0.2036, 0.2355, 0.2759, 0.3418 },
            { 0.1201, 0.1458, 0.1696, 0.1908, 0.2192, 0.2514, 0.2815, 0.3322, 0.4601 },
            { 0.1244, 0.1518, 0.1737, 0.1980, 0.2185, 0.2526, 0.2850, 0.3184, 0.3925 },
            { 0.1392, 0.1607, 0.1827, 0.2075, 0.2299, 0.2627, 0.3017, 0.3566, 0.4414 },
            { 0.1422, 0.1720, 0.1948, 0.2138, 0.2446, 0.2737, 0.3121, 0.3826, 0.4803 },
            { 0.1691, 0.2035, 0.2262, 0.2520, 0.2773, 0.3124, 0.3542, 0.4081, 0.4887 },
            { 0.1735, 0.2057, 0.2328, 0.2653, 0.2986, 0.3441, 0.3890, 0.4416, 0.5353 },
            { 0.2013, 0.2340, 0.2630, 0.2945, 0.3359, 0.3663, 0.4250, 0.4761, 0.5744 },
            { 0.2309, 0.2706, 0.3177, 0.3497, 0.3921, 0.4337, 0.4949, 0.5678, 0.7284 },
        };

        // ------------------------------------------------------------------ colors
        private static readonly Color Green_Color = Color.FromArgb(80, 200, 120);
        private static readonly Color Amber_Color = Color.FromArgb(240, 180, 60);
        private static readonly Color Red_Color = Color.FromArgb(235, 85, 85);
        private static readonly Color Blue_Color = Color.FromArgb(90, 160, 240);
        private static readonly Color Text_Color = Color.FromArgb(225, 225, 225);
        private static readonly Color Muted_Color = Color.FromArgb(150, 150, 150);
        private static readonly Color Panel_Background = Color.FromArgb(200, 18, 20, 26);

        // ------------------------------------------------------------------ state
        private bool? _is_one_minute_chart;
        private TimeZoneInfo _eastern_zone;
        private bool _eastern_zone_checked;

        private DateTime _globex_day_start = DateTime.MinValue;
        private decimal _day_high, _day_low, _day_close, _previous_day_close;
        private readonly List<decimal> _completed_day_ranges = new List<decimal>();
        private decimal _atr_for_today;

        // daily candles requested from ATAS (independent of how much 1-minute history the chart has)
        private readonly object _daily_lock = new object();
        private List<(DateTime day_start_utc, decimal atr_before)> _daily_atr = new List<(DateTime, decimal)>();
        private bool _daily_request_started;
        private string _daily_status = "";

        private class Forecast
        {
            public int Bar;
            public DateTime Time_Et;
            public string Session;              // "Asia" / "NY"
            public bool Calibrated_Time;        // inside the times the table was built on
            public decimal Atr;
            public decimal Movement_Points;
            public double Movement_Ratio;
            public int Bin;                     // 1..10
            public double[] Deciles_Points = new double[9];
            public decimal Decision_Price;
            // outcome
            public decimal Best_Move;
            public decimal High, Low;
            public bool Resolved;
            public bool Live;
            public bool Logged;
        }

        private Forecast _current;               // latest forecast (closed bars only)
        private readonly List<Forecast> _scheduled = new List<Forecast>();   // :00 / :30 forecasts for the coverage check
        private readonly object _lock = new object();
        private int _last_processed_bar = -1;
        private int _first_live_bar = -1;
        private bool _in_window;
        private string _outside_reason = "";

        public RangeForecast() : base(true)
        {
            DenyToChangePanel = true;
            EnableCustomDrawing = true;
            SubscribeToDrawingEvents(DrawingLayouts.Final);
            DataSeries[0].IsHidden = true;
        }

        protected override void OnRecalculate()
        {
            _is_one_minute_chart = null;
            _globex_day_start = DateTime.MinValue;
            _completed_day_ranges.Clear();
            _atr_for_today = 0;
            lock (_lock) { _current = null; _scheduled.Clear(); }
            _last_processed_bar = -1;
            _first_live_bar = -1;
        }

        // ------------------------------------------------------------------ calculation
        protected override void OnCalculate(int bar, decimal value)
        {
            if (_is_one_minute_chart == null && bar >= 3) _is_one_minute_chart = Check_One_Minute_Chart(bar);
            if (_is_one_minute_chart == false) return;
            if (!_daily_request_started) Start_Daily_Request();
            if (bar <= _last_processed_bar) return;      // work once per new bar, on CLOSED data only
            _last_processed_bar = bar;
            if (bar == CurrentBar - 1 && _first_live_bar < 0) _first_live_bar = bar;
            if (bar < 1) return;

            int closed = bar - 1;
            var closed_candle = GetCandle(closed);
            var closed_time_et = To_Eastern(closed_candle.Time);
            Update_Daily_Ranges(closed_candle, closed_time_et);

            lock (_lock)
            {
                foreach (var f in _scheduled)
                    if (!f.Resolved) Step_Outcome(f, closed, closed_candle);
            }

            // the decision time is the open of the new bar
            var bar_time_et = To_Eastern(GetCandle(bar).Time);
            var forecast = Make_Forecast(bar, bar_time_et);
            _in_window = In_Window(bar_time_et);
            lock (_lock)
            {
                _current = forecast;
                if (forecast != null && _in_window && (bar_time_et.Minute == 0 || bar_time_et.Minute == 30))
                {
                    forecast.Live = _first_live_bar >= 0;
                    _scheduled.Add(forecast);
                    if (_scheduled.Count > 3000) _scheduled.RemoveRange(0, 1000);
                }
            }
        }

        private void Update_Daily_Ranges(IndicatorCandle candle, DateTime time_et)
        {
            var day_start = time_et.Hour >= 18 ? time_et.Date.AddHours(18) : time_et.Date.AddDays(-1).AddHours(18);
            if (day_start != _globex_day_start)
            {
                if (_globex_day_start != DateTime.MinValue && _day_high > _day_low)
                {
                    // true range, same as the study: includes the gap from the prior day's close
                    decimal true_high = _previous_day_close > 0 ? Math.Max(_day_high, _previous_day_close) : _day_high;
                    decimal true_low = _previous_day_close > 0 ? Math.Min(_day_low, _previous_day_close) : _day_low;
                    _completed_day_ranges.Add(true_high - true_low);
                    _previous_day_close = _day_close;
                    if (_completed_day_ranges.Count > 200) _completed_day_ranges.RemoveAt(0);
                }
                _globex_day_start = day_start;
                _day_high = candle.High; _day_low = candle.Low; _day_close = candle.Close;
                int n = _completed_day_ranges.Count;
                _atr_for_today = n >= Atr_Days ? _completed_day_ranges.Skip(n - Atr_Days).Average() : 0;
            }
            else
            {
                if (candle.High > _day_high) _day_high = candle.High;
                if (candle.Low < _day_low) _day_low = candle.Low;
                _day_close = candle.Close;
            }
        }

        private Forecast Make_Forecast(int decision_bar, DateTime time_et)
        {
            int now = time_et.Hour * 100 + time_et.Minute;
            string session = (now >= 1800 || now < 200) ? "Asia" : (now >= 930 && now < 1600) ? "NY" : null;
            if (session == null) { _outside_reason = "No table for this time of day (Asia 18:00-02:00, NY 9:30-16:00)"; return null; }
            decimal atr = Atr_For(GetCandle(decision_bar).Time);
            if (atr <= 0) { _outside_reason = _daily_status.Length > 0 ? _daily_status : "Loading daily candles for ATR (or set Manual daily ATR)"; return null; }
            int last_closed = decision_bar - 1;
            if (last_closed - Movement_Lookback_Bars < 0) { _outside_reason = "Loading history"; return null; }

            // same as the study: the opens of the last N bars plus the last close, N one-minute changes
            decimal movement = 0;
            int first = last_closed - Movement_Lookback_Bars + 1;
            for (int k = first + 1; k <= last_closed; k++)
                movement += Math.Abs(GetCandle(k).Open - GetCandle(k - 1).Open);
            movement += Math.Abs(GetCandle(last_closed).Close - GetCandle(last_closed).Open);

            double ratio = (double)(movement / atr);
            bool asia = session == "Asia";
            var uppers = asia ? Asia_Bin_Upper : New_York_Bin_Upper;
            var table = asia ? Asia_Deciles : New_York_Deciles;
            int bin = 0;
            while (bin < uppers.Length - 1 && ratio >= uppers[bin]) bin++;

            var f = new Forecast
            {
                Bar = decision_bar,
                Time_Et = time_et,
                Session = session,
                Calibrated_Time = asia ? (now >= 2030 && now <= 2200) : (now >= 1000 && now <= 1030),
                Atr = atr,
                Movement_Points = movement,
                Movement_Ratio = ratio,
                Bin = bin + 1,
                Decision_Price = GetCandle(decision_bar).Open,
            };
            for (int i = 0; i < 9; i++) f.Deciles_Points[i] = table[bin, i] * (double)atr;
            f.High = f.Decision_Price; f.Low = f.Decision_Price;
            _outside_reason = "";
            return f;
        }

        // ATR known before the day of `bar_time_utc`: manual setting > daily candles > the chart's own 1-minute days
        private decimal Atr_For(DateTime bar_time_utc)
        {
            if (Manual_Atr_Points > 0) return Manual_Atr_Points;
            lock (_daily_lock)
            {
                for (int i = _daily_atr.Count - 1; i >= 0; i--)
                    if (_daily_atr[i].day_start_utc <= bar_time_utc) return _daily_atr[i].atr_before;
            }
            return _atr_for_today;     // only when the chart itself has 15+ days loaded
        }

        private void Start_Daily_Request()
        {
            _daily_request_started = true;
            var provider = CandlesDataProvider;
            if (provider == null) { _daily_status = "Daily candles unavailable: set Manual daily ATR in settings"; return; }
            _daily_status = "Loading daily candles for ATR...";
            Task.Run(async () =>
            {
                try
                {
                    var request = new CandleSeriesRequest { TimeFrame = CandleSeriesTimeFrame.Daily(), DaysToLoad = Math.Max(45, Atr_Days * 3) };
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var candles = await provider.GetCandlesAsync(request, timeout.Token);
                    if (candles == null || candles.Count < Atr_Days + 1)
                    {
                        _daily_status = $"Only {candles?.Count ?? 0} daily candles came back: set Manual daily ATR in settings";
                        return;
                    }
                    var ordered = candles.OrderBy(c => c.Time).ToList();
                    var true_ranges = new List<decimal>();
                    var result = new List<(DateTime, decimal)>();
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        // ATR known BEFORE day i = average true range of the Atr_Days days before it
                        if (true_ranges.Count >= Atr_Days)
                            result.Add((ordered[i].Time, true_ranges.Skip(true_ranges.Count - Atr_Days).Average()));
                        decimal previous_close = i > 0 ? ordered[i - 1].Close : ordered[i].Open;
                        true_ranges.Add(Math.Max(ordered[i].High, previous_close) - Math.Min(ordered[i].Low, previous_close));
                    }
                    lock (_daily_lock) _daily_atr = result;
                    _daily_status = "";
                    RecalculateValues();
                }
                catch (Exception ex)
                {
                    _daily_status = "Daily candles failed (" + ex.GetType().Name + "): set Manual daily ATR in settings";
                }
            });
        }

        private void Step_Outcome(Forecast f, int closed_bar, IndicatorCandle c)
        {
            if (closed_bar < f.Bar) return;
            if (c.High > f.High) f.High = c.High;
            if (c.Low < f.Low) f.Low = c.Low;
            f.Best_Move = Math.Max(f.High - f.Decision_Price, f.Decision_Price - f.Low);
            if (closed_bar - f.Bar + 1 >= 60)
            {
                f.Resolved = true;
                if (f.Live && !f.Logged) Log_Forecast(f);
            }
        }

        /// chance (0-100) that the best move reaches `target_points` within 60 min, from the 9 decile values
        private static double Reach_Chance(double[] deciles, double target_points)
        {
            double below;   // share of outcomes below the target
            if (target_points <= deciles[0]) below = 0.10 * target_points / Math.Max(deciles[0], 1e-9);
            else if (target_points >= deciles[8]) below = 0.95;
            else
            {
                int i = 0;
                while (i < 8 && target_points >= deciles[i + 1]) i++;
                double span = Math.Max(deciles[i + 1] - deciles[i], 1e-9);
                below = 0.10 * (i + 1) + 0.10 * (target_points - deciles[i]) / span;
            }
            return Math.Max(5, Math.Min(95, 100 * (1 - below)));
        }

        private (int count, double under_p70, double under_p90) Coverage()
        {
            List<Forecast> done;
            lock (_lock) done = _scheduled.Where(f => f.Resolved).ToList();
            if (done.Count == 0) return (0, 0, 0);
            var last = done.Skip(Math.Max(0, done.Count - Coverage_Window)).ToList();
            double p70 = 100.0 * last.Count(f => (double)f.Best_Move <= f.Deciles_Points[6]) / last.Count;
            double p90 = 100.0 * last.Count(f => (double)f.Best_Move <= f.Deciles_Points[8]) / last.Count;
            return (last.Count, p70, p90);
        }

        private void Log_Forecast(Forecast f)
        {
            f.Logged = true;
            if (!Write_Log) return;
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RangeForecast");
                Directory.CreateDirectory(folder);
                string instrument = string.Concat((InstrumentInfo?.Instrument ?? "instrument").Split(Path.GetInvalidFileNameChars()));
                string path = Path.Combine(folder, $"forecasts_{instrument}.csv");
                var inv = CultureInfo.InvariantCulture;
                var sb = new StringBuilder();
                if (!File.Exists(path))
                    sb.AppendLine("time_et,session,calibrated_time,atr,move30_pts,move_ratio,bin,p20,p50,p70,p90,actual_best_move_60,actual_range_60,within_p70,within_p90");
                sb.AppendLine(string.Join(",", new[]
                {
                    f.Time_Et.ToString("yyyy-MM-dd HH:mm", inv), f.Session, f.Calibrated_Time ? "y" : "n",
                    f.Atr.ToString("0.0", inv), f.Movement_Points.ToString("0.0", inv), f.Movement_Ratio.ToString("0.0000", inv), f.Bin.ToString(inv),
                    f.Deciles_Points[1].ToString("0.0", inv), f.Deciles_Points[4].ToString("0.0", inv), f.Deciles_Points[6].ToString("0.0", inv), f.Deciles_Points[8].ToString("0.0", inv),
                    f.Best_Move.ToString("0.0", inv), (f.High - f.Low).ToString("0.0", inv),
                    (double)f.Best_Move <= f.Deciles_Points[6] ? "y" : "n", (double)f.Best_Move <= f.Deciles_Points[8] ? "y" : "n",
                }));
                File.AppendAllText(path, sb.ToString());
            }
            catch { }
        }

        // ------------------------------------------------------------------ helpers
        private List<double> Parse_Targets(string text)
        {
            var list = new List<double>();
            foreach (var part in (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0) list.Add(v);
            return list;
        }

        private bool In_Window(DateTime time_et)
        {
            int now = time_et.Hour * 100 + time_et.Minute;
            bool Inside(bool on, int start, int end) =>
                on && (start <= end ? now >= start && now < end : now >= start || now < end);
            return Inside(New_York_Window_On, New_York_Window_Start, New_York_Window_End)
                || Inside(Asia_Window_On, Asia_Window_Start, Asia_Window_End);
        }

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

        // ------------------------------------------------------------------ drawing
        protected override void OnRender(RenderContext context, DrawingLayouts layout)
        {
            if (ChartInfo == null) return;
            var region = Container.Region;
            var font = new RenderFont("Arial", Font_Size);
            var bold_font = new RenderFont("Arial", Font_Size + 2);
            var lines = new List<(string text, Color color, bool bold)>();

            if (_is_one_minute_chart == false)
            {
                lines.Add(("Range Forecast runs on 1-minute charts.", Amber_Color, true));
                if (Show_Panel) Draw_Panel(context, region, font, bold_font, lines);
                return;
            }

            Forecast f;
            lock (_lock) f = _current;
            if (!_in_window && Hide_Outside_Windows) return;

            if (f == null)
            {
                lines.Add(("RANGE FORECAST", Muted_Color, true));
                lines.Add((_outside_reason.Length > 0 ? _outside_reason : "Waiting for data", Muted_Color, false));
                if (Show_Panel) Draw_Panel(context, region, font, bold_font, lines);
                return;
            }

            bool muted = !_in_window;
            Color Pick(Color c) => muted ? Muted_Color : c;
            var d = f.Deciles_Points;
            string size_word = f.Bin <= 3 ? "QUIET" : f.Bin <= 7 ? "NORMAL" : "BIG";
            Color size_color = f.Bin <= 3 ? Muted_Color : f.Bin <= 7 ? Text_Color : Green_Color;

            lines.Add(($"RANGE FORECAST  ·  {f.Session} {f.Time_Et:HH:mm}  ·  next 60 min", Pick(Text_Color), true));
            lines.Add(($"Size: {size_word} (bin {f.Bin}/10)   ATR {f.Atr:0}  ·  last {Movement_Lookback_Bars}m moved {f.Movement_Points:0} pts", Pick(size_color), false));
            lines.Add(($"Best move (either way): likely {d[1]:0}–{d[6]:0} pts  ·  median {d[4]:0}  ·  rare above {d[8]:0}", Pick(Text_Color), false));

            var targets = Parse_Targets(f.Session == "Asia" ? Asia_Target_List : New_York_Target_List);
            if (targets.Count > 0)
                lines.Add(("Reach in 60 min:  " + string.Join("   ", targets.Select(t => $"{t:0} → {Reach_Chance(d, t):0}%")), Pick(Text_Color), false));

            if (My_Target_Points > 0)
            {
                double chance = Reach_Chance(d, (double)My_Target_Points);
                // the best move counts either direction; a one-sided trade gets roughly the move in its favor
                string verdict = chance >= 50 ? "fits" : chance >= 25 ? "stretch" : "unlikely this hour";
                Color verdict_color = chance >= 50 ? Green_Color : chance >= 25 ? Amber_Color : Red_Color;
                lines.Add(($"Your +{My_Target_Points:0}: {verdict} ({chance:0}% either way)", Pick(verdict_color), true));
            }

            if (!f.Calibrated_Time)
                lines.Add((f.Session == "Asia" ? "Table built on 20:30–22:00 decisions  ·  less tested at this time"
                                               : "Table built on 10:00 / 10:30 decisions  ·  less tested at this time", Muted_Color, false));
            var cov = Coverage();
            if (cov.count >= 10)
            {
                bool drifting = cov.under_p70 < 60 || cov.under_p90 < 80;
                lines.Add(($"Last {cov.count} forecasts: {cov.under_p70:0}% under p70 · {cov.under_p90:0}% under p90 (target 70/90)" +
                           (drifting ? "  ·  market wider than forecast lately" : ""), drifting ? Amber_Color : Muted_Color, false));
            }
            lines.Add(("Size only, not direction.", Muted_Color, false));
            if (!_in_window) lines.Add(("Outside your windows", Muted_Color, true));

            if (Show_Band && _in_window) Draw_Band(context, region, f);
            if (Show_Panel) Draw_Panel(context, region, font, bold_font, lines);
        }

        private void Draw_Band(RenderContext context, Rectangle region, Forecast f)
        {
            int last_bar = CurrentBar - 1;
            if (last_bar < 2) return;
            int x_start = ChartInfo.GetXByBar(last_bar);
            int bar_width = Math.Max(1, ChartInfo.GetXByBar(last_bar) - ChartInfo.GetXByBar(last_bar - 1));
            int x_end = Math.Min(region.Right, x_start + bar_width * 60);
            if (x_end <= x_start) return;
            decimal center = f.Decision_Price;
            void Band(double points, int alpha)
            {
                int y_top = ChartInfo.GetYByPrice(center + (decimal)points);
                int y_bottom = ChartInfo.GetYByPrice(center - (decimal)points);
                context.FillRectangle(Color.FromArgb(alpha, Blue_Color), new Rectangle(x_start, y_top, x_end - x_start, Math.Max(1, y_bottom - y_top)));
            }
            Band(f.Deciles_Points[8], 18);   // p90
            Band(f.Deciles_Points[4], 30);   // p50
            var pen = new RenderPen(Color.FromArgb(120, Blue_Color), 1);
            int y_center = ChartInfo.GetYByPrice(center);
            context.DrawLine(pen, x_start, y_center, x_end, y_center);
        }

        // ------------------------------------------------------------------ drag the panel with the left mouse button
        private Rectangle _panel_rectangle = Rectangle.Empty;
        private bool _dragging_panel;
        private Point _drag_start_mouse;
        private Point _drag_start_offset;

        public override bool ProcessMouseDown(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            if (Show_Panel && e.Button == OFT.Rendering.Control.RenderControlMouseButtons.Left && _panel_rectangle.Contains(e.X, e.Y))
            {
                _dragging_panel = true;
                _drag_start_mouse = new Point(e.X, e.Y);
                _drag_start_offset = new Point(Panel_Offset_X, Panel_Offset_Y);
                return true;
            }
            return base.ProcessMouseDown(e);
        }

        public override bool ProcessMouseMove(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            if (_dragging_panel)
            {
                Panel_Offset_X = _drag_start_offset.X + (e.X - _drag_start_mouse.X);
                Panel_Offset_Y = _drag_start_offset.Y + (e.Y - _drag_start_mouse.Y);
                RedrawChart();
                return true;
            }
            return base.ProcessMouseMove(e);
        }

        public override bool ProcessMouseUp(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            if (_dragging_panel) { _dragging_panel = false; return true; }
            return base.ProcessMouseUp(e);
        }

        public override OFT.Rendering.StdCursor GetCursor(OFT.Rendering.Control.RenderControlMouseEventArgs e)
        {
            if (Show_Panel && (_dragging_panel || _panel_rectangle.Contains(e.X, e.Y))) return OFT.Rendering.StdCursor.SizeAll;
            return base.GetCursor(e);
        }

        private void Draw_Panel(RenderContext context, Rectangle region, RenderFont font, RenderFont bold_font, List<(string text, Color color, bool bold)> lines)
        {
            if (lines.Count == 0) return;
            const int padding = 8, line_gap = 3;
            int width = 0, height = padding * 2;
            foreach (var line in lines)
            {
                var size = context.MeasureString(line.text, line.bold ? bold_font : font);
                width = Math.Max(width, size.Width);
                height += size.Height + line_gap;
            }
            width += padding * 2;
            bool on_left = Panel_Corner == Range_Panel_Corner.Top_Left || Panel_Corner == Range_Panel_Corner.Bottom_Left;
            bool on_top = Panel_Corner == Range_Panel_Corner.Top_Left || Panel_Corner == Range_Panel_Corner.Top_Right;
            int x = (on_left ? region.Left + 10 : region.Right - width - 70) + Panel_Offset_X;
            int y = (on_top ? region.Top + 30 : region.Bottom - height - 30) + Panel_Offset_Y;
            x = Math.Max(region.Left, Math.Min(x, region.Right - width));
            y = Math.Max(region.Top, Math.Min(y, region.Bottom - height));
            _panel_rectangle = new Rectangle(x, y, width, height);
            context.FillRectangle(Panel_Background, _panel_rectangle);
            int text_y = y + padding;
            foreach (var line in lines)
            {
                var line_font = line.bold ? bold_font : font;
                var size = context.MeasureString(line.text, line_font);
                context.DrawString(line.text, line_font, line.color, new Rectangle(x + padding, text_y, size.Width + 2, size.Height));
                text_y += size.Height + line_gap;
            }
        }
    }
}
