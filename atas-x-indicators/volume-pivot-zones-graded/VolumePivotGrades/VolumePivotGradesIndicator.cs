using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Linq;
using ATAS.Indicators;
using OFT.Attributes;
using OFT.Rendering.Context;
using OFT.Rendering.Tools;
using Utils.Common.Logging;
using VolumePivotGrades.Core;

namespace VolumePivotGrades;

public enum MinGrade { C, B, A }

// Volume Pivot Zones (Graded) for ATAS X.
// Places every volume-validated pivot zone (BigBeluga-style box + CVD line) and grades it A/B/C from
// what is measurable on the chart: volume strength, key-level / value-area confluence, stacking with
// other pivots, and CVD. All logic lives in VolumePivotGrades.Core (no ATAS types, unit-tested).
// This file only feeds closed bars + footprint in and draws. No key levels are drawn here.
[DisplayName("Volume Pivot Zones (Graded)")]
[Category("Custom")]
public class VolumePivotGradesIndicator : Indicator
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
    private static readonly RenderFont Font = new("Arial", 9);
    private static readonly RenderFont FontBig = new("Arial", 10);

    private PivotGrader _grader;
    private int _lastClosedBar = -1;

    public VolumePivotGradesIndicator() : base(true)
    {
        DenyToChangePanel = true;
        EnableCustomDrawing = true;
        SubscribeToDrawingEvents(DrawingLayouts.Final | DrawingLayouts.LatestBar);
    }

    private void Set<T>(ref T field, T value)
    {
        field = value;
        RecalculateValues();
    }

    private static TimeSpan Hhmm(int v) => new(Math.Clamp(v / 100, 0, 23), Math.Clamp(v % 100, 0, 59), 0);

    // =====================================================================================
    // 1. Pivots
    // =====================================================================================
    private int _resLen = 30, _supLen = 30, _volAvg = 90, _atrLen = 100, _breakCloses = 1, _lifetime = 1440;
    private double _volMult = 1.2, _zoneAtr = 1.0;
    private VolumeTest _volTest = VolumeTest.PivotBarOnly;
    private CvdSource _cvdSource = CvdSource.RealDelta;

    [Display(Name = "Resistance pivot length", GroupName = "1. Pivots", Order = 10, Description = "Bars on each side of a swing high.")]
    public int ResLen { get => _resLen; set => Set(ref _resLen, Math.Max(2, value)); }
    [Display(Name = "Support pivot length", GroupName = "1. Pivots", Order = 20, Description = "Bars on each side of a swing low.")]
    public int SupLen { get => _supLen; set => Set(ref _supLen, Math.Max(2, value)); }
    [Display(Name = "Volume MA length", GroupName = "1. Pivots", Order = 30)]
    public int VolAvgLen { get => _volAvg; set => Set(ref _volAvg, Math.Max(1, value)); }
    [Display(Name = "Volume threshold (x MA)", GroupName = "1. Pivots", Order = 40, Description = "Pivot bar volume must beat this multiple of the volume MA.")]
    public double VolMult { get => _volMult; set => Set(ref _volMult, value); }
    [Display(Name = "Volume test", GroupName = "1. Pivots", Order = 50, Description = "PivotBarOnly = BigBeluga. Cluster3Bar = pivot bar plus its neighbours.")]
    public VolumeTest VolTest { get => _volTest; set => Set(ref _volTest, value); }
    [Display(Name = "Zone height (x ATR)", GroupName = "1. Pivots", Order = 60, Description = "Zone = pivot candle body edge outward by this many ATR (ATR = average bar range).")]
    public double ZoneAtrMult { get => _zoneAtr; set => Set(ref _zoneAtr, value); }
    [Display(Name = "ATR length", GroupName = "1. Pivots", Order = 70)]
    public int AtrLen { get => _atrLen; set => Set(ref _atrLen, Math.Max(1, value)); }
    [Display(Name = "Break confirmation closes", GroupName = "1. Pivots", Order = 80)]
    public int BreakConfirmCloses { get => _breakCloses; set => Set(ref _breakCloses, Math.Max(1, value)); }
    [Display(Name = "Zone lifetime (bars)", GroupName = "1. Pivots", Order = 90, Description = "1440 = one day of 1-minute bars.")]
    public int ZoneLifetimeBars { get => _lifetime; set => Set(ref _lifetime, Math.Max(10, value)); }
    [Display(Name = "CVD source", GroupName = "1. Pivots", Order = 100,
        Description = "RealDelta = ATAS order-flow delta. CandleDirection = BigBeluga's proxy (bar volume signed by candle color).")]
    public CvdSource CvdSourceSetting { get => _cvdSource; set => Set(ref _cvdSource, value); }

    // =====================================================================================
    // 2. Grading
    // =====================================================================================
    private double _confTol = 0.5, _stackTol = 1.0, _strongVol = 1.5, _veryStrongVol = 2.0;
    private int _stackLookback = 1440, _gradeA = 5, _gradeB = 3;

    [Display(Name = "Confluence distance (x ATR)", GroupName = "2. Grading", Order = 10,
        Description = "A key level counts if it is inside the zone or within this many ATR of it.")]
    public double ConfluenceTolAtr { get => _confTol; set => Set(ref _confTol, Math.Max(0, value)); }
    [Display(Name = "Stacking distance (x ATR)", GroupName = "2. Grading", Order = 20,
        Description = "Two pivots are in the same area if their zones overlap or are within this many ATR.")]
    public double StackTolAtr { get => _stackTol; set => Set(ref _stackTol, Math.Max(0, value)); }
    [Display(Name = "Stacking lookback (bars)", GroupName = "2. Grading", Order = 30)]
    public int StackLookbackBars { get => _stackLookback; set => Set(ref _stackLookback, Math.Max(1, value)); }
    [Display(Name = "Strong volume (+1)", GroupName = "2. Grading", Order = 40)]
    public double StrongVolume { get => _strongVol; set => Set(ref _strongVol, value); }
    [Display(Name = "Very strong volume (+2)", GroupName = "2. Grading", Order = 50)]
    public double VeryStrongVolume { get => _veryStrongVol; set => Set(ref _veryStrongVol, value); }
    [Display(Name = "Grade A minimum score (of 7)", GroupName = "2. Grading", Order = 60)]
    public int GradeAMin { get => _gradeA; set => Set(ref _gradeA, Math.Clamp(value, 0, 7)); }
    [Display(Name = "Grade B minimum score (of 7)", GroupName = "2. Grading", Order = 70)]
    public int GradeBMin { get => _gradeB; set => Set(ref _gradeB, Math.Clamp(value, 0, 7)); }

    // =====================================================================================
    // 3. Levels used for confluence (not drawn)
    // =====================================================================================
    private bool _asia = true, _london = true, _ny = true, _daily = true, _weekly = true, _monthly = true, _h4 = true;
    private bool _tdo = true, _o8 = true, _o10 = true, _o14 = true, _o20 = true, _va = true;
    private int _asiaS = 2000, _asiaE = 200, _lonS = 200, _lonE = 800, _nyS = 800, _nyE = 1600;

    [Display(Name = "Asia high/low/open", GroupName = "3. Confluence levels", Order = 10)]
    public bool Asia { get => _asia; set => Set(ref _asia, value); }
    [Display(Name = "Asia start (HHMM ET)", GroupName = "3. Confluence levels", Order = 11)]
    public int AsiaStart { get => _asiaS; set => Set(ref _asiaS, value); }
    [Display(Name = "Asia end (HHMM ET)", GroupName = "3. Confluence levels", Order = 12)]
    public int AsiaEnd { get => _asiaE; set => Set(ref _asiaE, value); }
    [Display(Name = "London high/low/open", GroupName = "3. Confluence levels", Order = 20)]
    public bool London { get => _london; set => Set(ref _london, value); }
    [Display(Name = "London start (HHMM ET)", GroupName = "3. Confluence levels", Order = 21)]
    public int LondonStart { get => _lonS; set => Set(ref _lonS, value); }
    [Display(Name = "London end (HHMM ET)", GroupName = "3. Confluence levels", Order = 22)]
    public int LondonEnd { get => _lonE; set => Set(ref _lonE, value); }
    [Display(Name = "New York high/low/open", GroupName = "3. Confluence levels", Order = 30)]
    public bool NewYork { get => _ny; set => Set(ref _ny, value); }
    [Display(Name = "New York start (HHMM ET)", GroupName = "3. Confluence levels", Order = 31)]
    public int NewYorkStart { get => _nyS; set => Set(ref _nyS, value); }
    [Display(Name = "New York end (HHMM ET)", GroupName = "3. Confluence levels", Order = 32)]
    public int NewYorkEnd { get => _nyE; set => Set(ref _nyE, value); }
    [Display(Name = "Daily open + prior day high/low", GroupName = "3. Confluence levels", Order = 40)]
    public bool Daily { get => _daily; set => Set(ref _daily, value); }
    [Display(Name = "Weekly open + prior week high/low", GroupName = "3. Confluence levels", Order = 50)]
    public bool Weekly { get => _weekly; set => Set(ref _weekly, value); }
    [Display(Name = "Monthly open + prior month high/low", GroupName = "3. Confluence levels", Order = 60)]
    public bool Monthly { get => _monthly; set => Set(ref _monthly, value); }
    [Display(Name = "Prior 4H high/mid/low", GroupName = "3. Confluence levels", Order = 70)]
    public bool Prev4H { get => _h4; set => Set(ref _h4, value); }
    [Display(Name = "True day open (00:00)", GroupName = "3. Confluence levels", Order = 80)]
    public bool TrueDayOpen { get => _tdo; set => Set(ref _tdo, value); }
    [Display(Name = "08:00 open", GroupName = "3. Confluence levels", Order = 81)]
    public bool Open0800 { get => _o8; set => Set(ref _o8, value); }
    [Display(Name = "10:00 open", GroupName = "3. Confluence levels", Order = 82)]
    public bool Open1000 { get => _o10; set => Set(ref _o10, value); }
    [Display(Name = "14:00 open", GroupName = "3. Confluence levels", Order = 83)]
    public bool Open1400 { get => _o14; set => Set(ref _o14, value); }
    [Display(Name = "20:00 open", GroupName = "3. Confluence levels", Order = 84)]
    public bool Open2000 { get => _o20; set => Set(ref _o20, value); }
    [Display(Name = "Value area (POC/VAH/VAL, today + prior day)", GroupName = "3. Confluence levels", Order = 90)]
    public bool ValueArea { get => _va; set => Set(ref _va, value); }

    // =====================================================================================
    // 4. Display (no recalculation needed)
    // =====================================================================================
    [Display(Name = "Minimum grade shown", GroupName = "4. Display", Order = 10)]
    public MinGrade MinGradeShown { get; set; } = MinGrade.C;
    [Display(Name = "Zones drawn (most recent)", GroupName = "4. Display", Order = 20)]
    public int ZonesShown { get; set; } = 40;
    [Display(Name = "Show ended zones", GroupName = "4. Display", Order = 30,
        Description = "Invalidated (chopped both ways) and expired zones stay on the chart, faded.")]
    public bool ShowEnded { get; set; } = true;
    [Display(Name = "Show CVD line", GroupName = "4. Display", Order = 40)]
    public bool ShowCvdLine { get; set; } = true;
    [Display(Name = "Show grade breakdown", GroupName = "4. Display", Order = 50,
        Description = "Label shows score, volume, confluent levels and stack count.")]
    public bool ShowBreakdown { get; set; } = true;
    [Display(Name = "Alert on new A-grade pivot", GroupName = "4. Display", Order = 60)]
    public bool AlertOnA { get; set; } = true;

    // =====================================================================================
    // 5. Colors & opacity (no recalculation needed)
    // =====================================================================================
    [Display(Name = "Resistance color", GroupName = "5. Colors & opacity", Order = 10)]
    public Color ResColor { get; set; } = Color.FromArgb(255, 33, 150, 243);   // BigBeluga blue
    [Display(Name = "Support color", GroupName = "5. Colors & opacity", Order = 20)]
    public Color SupColor { get; set; } = Color.FromArgb(255, 255, 193, 59);   // BigBeluga amber
    [Display(Name = "CVD line color", GroupName = "5. Colors & opacity", Order = 30)]
    public Color CvdColor { get; set; } = Color.WhiteSmoke;
    [Display(Name = "Broken zones flip color", GroupName = "5. Colors & opacity", Order = 40,
        Description = "Like BigBeluga: a broken resistance turns support-colored and vice versa.")]
    public bool FlipColorOnBreak { get; set; } = true;

    [Display(Name = "A fill opacity %", GroupName = "5. Colors & opacity", Order = 50)]
    public int FillA { get; set; } = 28;
    [Display(Name = "B fill opacity %", GroupName = "5. Colors & opacity", Order = 51)]
    public int FillB { get; set; } = 15;
    [Display(Name = "C fill opacity %", GroupName = "5. Colors & opacity", Order = 52)]
    public int FillC { get; set; } = 6;
    [Display(Name = "A border opacity %", GroupName = "5. Colors & opacity", Order = 60)]
    public int BorderA { get; set; } = 100;
    [Display(Name = "B border opacity %", GroupName = "5. Colors & opacity", Order = 61)]
    public int BorderB { get; set; } = 67;
    [Display(Name = "C border opacity %", GroupName = "5. Colors & opacity", Order = 62)]
    public int BorderC { get; set; } = 31;
    [Display(Name = "Text opacity %", GroupName = "5. Colors & opacity", Order = 70)]
    public int TextOpacity { get; set; } = 100;
    [Display(Name = "CVD line opacity %", GroupName = "5. Colors & opacity", Order = 80)]
    public int CvdOpacity { get; set; } = 80;
    [Display(Name = "Ended zones opacity % (of normal)", GroupName = "5. Colors & opacity", Order = 90,
        Description = "How visible invalidated / expired zones are compared with live ones.")]
    public int EndedOpacity { get; set; } = 35;

    private GraderSettings BuildSettings()
    {
        var tick = InstrumentInfo?.TickSize ?? 0m;
        return new GraderSettings
        {
            ResLen = _resLen, SupLen = _supLen, VolAvgLen = _volAvg, VolMult = _volMult, VolumeTest = _volTest,
            AtrLen = _atrLen, ZoneAtrMult = _zoneAtr, BreakConfirmCloses = _breakCloses, ZoneLifetimeBars = _lifetime,
            CvdSource = _cvdSource,
            ConfluenceTolAtr = _confTol, StackTolAtr = _stackTol, StackLookbackBars = _stackLookback,
            StrongVolume = _strongVol, VeryStrongVolume = _veryStrongVol, GradeAMin = _gradeA, GradeBMin = _gradeB,
            TickSize = tick > 0 ? tick : 0.25m,
            Levels = new KeyLevelSettings
            {
                Asia = _asia, AsiaStart = Hhmm(_asiaS), AsiaEnd = Hhmm(_asiaE),
                London = _london, LondonStart = Hhmm(_lonS), LondonEnd = Hhmm(_lonE),
                NewYork = _ny, NewYorkStart = Hhmm(_nyS), NewYorkEnd = Hhmm(_nyE),
                Daily = _daily, Weekly = _weekly, Monthly = _monthly, Prev4H = _h4,
                TrueDayOpen = _tdo, Open0800 = _o8, Open1000 = _o10, Open1400 = _o14, Open2000 = _o20,
                ValueArea = _va,
            },
        };
    }

    // =====================================================================================
    // Calculation: each bar processed once, when it closes.
    // =====================================================================================
    protected override void OnCalculate(int bar, decimal value)
    {
        if (bar == 0 || _grader is null)
        {
            _grader = new PivotGrader(BuildSettings());
            _lastClosedBar = -1;
        }
        var lastClosed = bar == CurrentBar - 1 ? bar - 1 : bar;
        for (var i = _lastClosedBar + 1; i <= lastClosed; i++)
        {
            ProcessClosedBar(i);
            _lastClosedBar = i;
        }
    }

    private void ProcessClosedBar(int bar)
    {
        var c = GetCandle(bar);
        var timeEt = TimeZoneInfo.ConvertTimeFromUtc(c.Time, Eastern);

        List<PriceLevel> levels = null;
        try
        {
            var all = c.GetAllPriceLevels();
            if (all is not null)
            {
                levels = new List<PriceLevel>();
                foreach (var pl in all) levels.Add(new PriceLevel(pl.Price, pl.Volume, pl.Ask - pl.Bid));
            }
        }
        catch
        {
            levels = null;
        }

        IReadOnlyList<PivotZone> created;
        try
        {
            created = _grader.OnBarClose(new Bar(timeEt, c.Open, c.High, c.Low, c.Close, c.Volume, c.Delta, levels));
        }
        catch (Exception e)
        {
            this.LogError($"VolumePivotGrades: error at bar {bar}: {e.Message}");
            return;
        }

        if (!AlertOnA || bar < CurrentBar - 3) return;
        var instrument = InstrumentInfo?.Instrument ?? string.Empty;
        foreach (var z in created.Where(z => z.Grade == 'A'))
        {
            var where = z.Side == ZoneSide.Resistance ? $"resistance {z.Bottom:0.00}-{z.Top:0.00}" : $"support {z.Bottom:0.00}-{z.Top:0.00}";
            var conf = z.Confluences.Count > 0 ? " on " + string.Join(", ", z.Confluences) : "";
            AddAlert(string.Empty, instrument, $"{instrument} A-grade volume pivot: {where}{conf} ({z.Score}/7)",
                z.Side == ZoneSide.Resistance ? Color.SteelBlue : Color.DarkGoldenrod, Color.White);
        }
    }

    // =====================================================================================
    // Rendering
    // =====================================================================================
    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        if (_grader is null || CurrentBar <= 1) return;
        try
        {
            DrawZones(context);
        }
        catch (Exception e)
        {
            this.LogError($"VolumePivotGrades: render error: {e.Message}");
        }
    }

    private int LastBar => CurrentBar - 1;
    private int X(int bar) => ChartInfo.PriceChartContainer.GetXByBar(Math.Clamp(bar, 0, LastBar), true);
    private int Y(decimal price) => ChartInfo.PriceChartContainer.GetYByPrice(price, false);

    private static int A(int pct) => Math.Clamp((int)Math.Round(Math.Clamp(pct, 0, 100) * 2.55), 0, 255);

    private (int Fill, int Border, int Text) Alphas(char grade) => grade switch
    {
        'A' => (A(FillA), A(BorderA), A(TextOpacity)),
        'B' => (A(FillB), A(BorderB), A(TextOpacity) * 85 / 100),
        _ => (A(FillC), A(BorderC), A(TextOpacity) * 60 / 100),
    };

    private void DrawZones(RenderContext ctx)
    {
        var zones = _grader.Zones;
        var minGrade = MinGradeShown switch { MinGrade.A => 'A', MinGrade.B => 'B', _ => 'C' };
        var drawn = 0;
        for (var k = zones.Count - 1; k >= 0 && drawn < ZonesShown; k--)
        {
            var z = zones[k];
            if (z.Grade > minGrade) continue;            // 'A' < 'B' < 'C'
            if (!z.IsLive && !ShowEnded) continue;

            var x1 = X(z.PivotBarIndex);
            var x2 = X(z.EndBar ?? LastBar);
            if (x2 < ChartArea.Left || x1 > ChartArea.Right) continue;
            drawn++;

            var flipped = FlipColorOnBreak && z.State == ZoneState.Broken;
            var baseCol = z.Side == ZoneSide.Resistance ? (flipped ? SupColor : ResColor) : (flipped ? ResColor : SupColor);
            baseCol = Color.FromArgb(255, baseCol);
            var (fa, ba, ta) = Alphas(z.Grade);
            if (!z.IsLive)
            {
                var endedPct = Math.Clamp(EndedOpacity, 0, 100);
                fa = fa * endedPct / 100; ba = ba * endedPct / 100; ta = ta * endedPct / 100;
            }

            var yTop = Y(z.Top);
            var yBot = Y(z.Bottom);
            var rect = new Rectangle(x1, yTop, Math.Max(2, x2 - x1), Math.Max(2, yBot - yTop));
            ctx.FillRectangle(Color.FromArgb(fa, baseCol), rect);
            ctx.DrawRectangle(new RenderPen(Color.FromArgb(ba, baseCol)), rect);

            if (ShowCvdLine)
            {
                var ca = A(CvdOpacity);
                if (!z.IsLive) ca = ca * Math.Clamp(EndedOpacity, 0, 100) / 100;
                DrawCvd(ctx, z, yTop, yBot, Color.FromArgb(ca, Color.FromArgb(255, CvdColor)));
            }

            var textCol = Color.FromArgb(ta, baseCol);
            var head = $"{z.Grade}  {z.Score}/7";
            var detail = ShowBreakdown
                ? $"{z.RelVolume:0.0}x vol" + (z.Confluences.Count > 0 ? " · " + string.Join(", ", z.Confluences.Take(3)) : "") +
                  (z.StackCount > 0 ? $" · stack {z.StackCount}" : "")
                : "";
            var yText = z.Side == ZoneSide.Resistance ? yTop - 15 : yBot + 2;
            ctx.DrawString(head, FontBig, textCol, x1 + 2, yText);
            if (detail.Length > 0) ctx.DrawString(detail, Font, textCol, x1 + 48, yText + 1);
            ctx.DrawString($"CVD {Short(z.Cvd)}", Font, textCol, x2 + 4, yTop + Math.Max(0, (yBot - yTop) / 2 - 6));
        }
    }

    /// <summary>BigBeluga's CVD line: the zone's running delta, scaled between its min and max to fit inside the box.</summary>
    private void DrawCvd(RenderContext ctx, PivotZone z, int yTop, int yBot, Color col)
    {
        var path = z.CvdPath;
        if (path.Count < 2) return;
        decimal min = path.Min(), max = path.Max();
        var range = max - min;
        int YOf(decimal v) => range == 0 ? (yTop + yBot) / 2 : yBot - (int)((v - min) / range * (yBot - yTop));

        var pen = new RenderPen(col);
        var step = Math.Max(1, path.Count / 400);
        int? px = null, py = null;
        for (var k = 0; k < path.Count; k += step)
        {
            var bar = z.PivotBarIndex + k;
            if (bar > LastBar) break;
            var x = X(bar);
            var y = YOf(path[k]);
            if (px is not null && x >= ChartArea.Left - 50 && px <= ChartArea.Right + 50) ctx.DrawLine(pen, px.Value, py.Value, x, y);
            px = x; py = y;
        }
    }

    private static string Short(decimal v)
    {
        var a = Math.Abs(v);
        var s = a >= 1_000_000 ? $"{a / 1_000_000:0.0}M" : a >= 1_000 ? $"{a / 1_000:0.0}K" : $"{a:0}";
        return v < 0 ? "-" + s : s;
    }
}
