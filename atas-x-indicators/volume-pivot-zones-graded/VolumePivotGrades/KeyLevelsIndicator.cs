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

// Key Levels for ATAS X: Asia / London / New York high-low-open, daily, weekly, monthly, prior 4H
// high-mid-low, and the true day / 08:00 / 10:00 / 14:00 / 20:00 opens. Every group can be switched
// on or off and recolored. Uses the same level engine the graded pivot indicator uses for confluence,
// so what you see here is exactly what the grader counts.
[DisplayName("Key Levels (Sessions / Opens / HTF)")]
[Category("Custom")]
public class KeyLevelsIndicator : Indicator
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
    private static readonly RenderFont Font = new("Arial", 9);

    private KeyLevelHistory _history;
    private int _lastClosedBar = -1;

    public KeyLevelsIndicator() : base(true)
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
    // 1. Levels on/off (+ session times)
    // =====================================================================================
    private bool _asia = true, _london = true, _ny = true, _daily = true, _weekly = true, _monthly = true, _h4 = true;
    private bool _tdo = true, _o8 = true, _o10 = true, _o14 = true, _o20 = true, _dev = true;
    private int _asiaS = 2000, _asiaE = 200, _lonS = 200, _lonE = 800, _nyS = 800, _nyE = 1600;

    [Display(Name = "Asia high/low/open", GroupName = "1. Levels", Order = 10)]
    public bool Asia { get => _asia; set => Set(ref _asia, value); }
    [Display(Name = "Asia start (HHMM ET)", GroupName = "1. Levels", Order = 11)]
    public int AsiaStart { get => _asiaS; set => Set(ref _asiaS, value); }
    [Display(Name = "Asia end (HHMM ET)", GroupName = "1. Levels", Order = 12)]
    public int AsiaEnd { get => _asiaE; set => Set(ref _asiaE, value); }
    [Display(Name = "London high/low/open", GroupName = "1. Levels", Order = 20)]
    public bool London { get => _london; set => Set(ref _london, value); }
    [Display(Name = "London start (HHMM ET)", GroupName = "1. Levels", Order = 21)]
    public int LondonStart { get => _lonS; set => Set(ref _lonS, value); }
    [Display(Name = "London end (HHMM ET)", GroupName = "1. Levels", Order = 22)]
    public int LondonEnd { get => _lonE; set => Set(ref _lonE, value); }
    [Display(Name = "New York high/low/open", GroupName = "1. Levels", Order = 30)]
    public bool NewYork { get => _ny; set => Set(ref _ny, value); }
    [Display(Name = "New York start (HHMM ET)", GroupName = "1. Levels", Order = 31)]
    public int NewYorkStart { get => _nyS; set => Set(ref _nyS, value); }
    [Display(Name = "New York end (HHMM ET)", GroupName = "1. Levels", Order = 32)]
    public int NewYorkEnd { get => _nyE; set => Set(ref _nyE, value); }
    [Display(Name = "Daily open + prior day high/low", GroupName = "1. Levels", Order = 40)]
    public bool Daily { get => _daily; set => Set(ref _daily, value); }
    [Display(Name = "Weekly open + prior week high/low", GroupName = "1. Levels", Order = 50)]
    public bool Weekly { get => _weekly; set => Set(ref _weekly, value); }
    [Display(Name = "Monthly open + prior month high/low", GroupName = "1. Levels", Order = 60)]
    public bool Monthly { get => _monthly; set => Set(ref _monthly, value); }
    [Display(Name = "Prior 4H high/mid/low", GroupName = "1. Levels", Order = 70)]
    public bool Prev4H { get => _h4; set => Set(ref _h4, value); }
    [Display(Name = "True day open (00:00)", GroupName = "1. Levels", Order = 80)]
    public bool TrueDayOpen { get => _tdo; set => Set(ref _tdo, value); }
    [Display(Name = "08:00 open", GroupName = "1. Levels", Order = 81)]
    public bool Open0800 { get => _o8; set => Set(ref _o8, value); }
    [Display(Name = "10:00 open", GroupName = "1. Levels", Order = 82)]
    public bool Open1000 { get => _o10; set => Set(ref _o10, value); }
    [Display(Name = "14:00 open", GroupName = "1. Levels", Order = 83)]
    public bool Open1400 { get => _o14; set => Set(ref _o14, value); }
    [Display(Name = "20:00 open", GroupName = "1. Levels", Order = 84)]
    public bool Open2000 { get => _o20; set => Set(ref _o20, value); }
    [Display(Name = "Show developing session/day high & low", GroupName = "1. Levels", Order = 90,
        Description = "The running high/low of the session or day still in progress (dashed).")]
    public bool ShowDeveloping { get => _dev; set => Set(ref _dev, value); }

    // =====================================================================================
    // 2. Display (no recalculation needed)
    // =====================================================================================
    [Display(Name = "Days of past levels shown", GroupName = "2. Display", Order = 10,
        Description = "0 = only the current levels. Past days keep the levels they had at the time.")]
    public int HistoryDays { get; set; } = 2;
    [Display(Name = "Extend current levels to the right edge", GroupName = "2. Display", Order = 20)]
    public bool ExtendRight { get; set; } = true;
    [Display(Name = "Show labels", GroupName = "2. Display", Order = 30)]
    public bool ShowLabels { get; set; } = true;
    [Display(Name = "Show price in label", GroupName = "2. Display", Order = 40)]
    public bool ShowPriceInLabel { get; set; } = true;
    [Display(Name = "Merge labels within (ticks)", GroupName = "2. Display", Order = 50)]
    public int MergeTicks { get; set; } = 2;
    [Display(Name = "Line width", GroupName = "2. Display", Order = 60)]
    public int LineWidth { get; set; } = 1;
    [Display(Name = "Line opacity %", GroupName = "2. Display", Order = 70)]
    public int LineOpacity { get; set; } = 70;
    [Display(Name = "Label opacity %", GroupName = "2. Display", Order = 80)]
    public int LabelOpacity { get; set; } = 90;
    [Display(Name = "Past levels opacity % (of normal)", GroupName = "2. Display", Order = 90)]
    public int PastOpacity { get; set; } = 40;

    // =====================================================================================
    // 3. Colors
    // =====================================================================================
    [Display(Name = "Asia", GroupName = "3. Colors", Order = 10)]
    public Color AsiaColor { get; set; } = Color.FromArgb(255, 171, 71, 188);
    [Display(Name = "London", GroupName = "3. Colors", Order = 20)]
    public Color LondonColor { get; set; } = Color.FromArgb(255, 66, 165, 245);
    [Display(Name = "New York", GroupName = "3. Colors", Order = 30)]
    public Color NewYorkColor { get; set; } = Color.FromArgb(255, 255, 167, 38);
    [Display(Name = "Daily", GroupName = "3. Colors", Order = 40)]
    public Color DailyColor { get; set; } = Color.FromArgb(255, 238, 238, 238);
    [Display(Name = "Weekly", GroupName = "3. Colors", Order = 50)]
    public Color WeeklyColor { get; set; } = Color.FromArgb(255, 102, 187, 106);
    [Display(Name = "Monthly", GroupName = "3. Colors", Order = 60)]
    public Color MonthlyColor { get; set; } = Color.FromArgb(255, 239, 83, 80);
    [Display(Name = "Prior 4H", GroupName = "3. Colors", Order = 70)]
    public Color H4Color { get; set; } = Color.FromArgb(255, 144, 164, 174);
    [Display(Name = "Time opens", GroupName = "3. Colors", Order = 80)]
    public Color OpensColor { get; set; } = Color.FromArgb(255, 255, 238, 88);

    private KeyLevelSettings BuildSettings() => new()
    {
        Asia = _asia, AsiaStart = Hhmm(_asiaS), AsiaEnd = Hhmm(_asiaE),
        London = _london, LondonStart = Hhmm(_lonS), LondonEnd = Hhmm(_lonE),
        NewYork = _ny, NewYorkStart = Hhmm(_nyS), NewYorkEnd = Hhmm(_nyE),
        Daily = _daily, Weekly = _weekly, Monthly = _monthly, Prev4H = _h4,
        TrueDayOpen = _tdo, Open0800 = _o8, Open1000 = _o10, Open1400 = _o14, Open2000 = _o20,
        ValueArea = false,
    };

    // =====================================================================================
    // Calculation
    // =====================================================================================
    protected override void OnCalculate(int bar, decimal value)
    {
        if (bar == 0 || _history is null)
        {
            _history = new KeyLevelHistory(BuildSettings());
            _lastClosedBar = -1;
        }
        // Includes the live bar's open/high/low as it forms, so a new session open shows immediately;
        // closed bars are processed once each.
        var lastClosed = bar == CurrentBar - 1 ? bar - 1 : bar;
        for (var i = _lastClosedBar + 1; i <= lastClosed; i++)
        {
            try
            {
                var c = GetCandle(i);
                var t = TimeZoneInfo.ConvertTimeFromUtc(c.Time, Eastern);
                _history.OnBarClose(new Bar(t, c.Open, c.High, c.Low, c.Close, c.Volume, c.Delta), _dev);
            }
            catch (Exception e)
            {
                this.LogError($"KeyLevels: error at bar {i}: {e.Message}");
            }
            _lastClosedBar = i;
        }
    }

    // =====================================================================================
    // Rendering
    // =====================================================================================
    private int LastBar => CurrentBar - 1;
    private int X(int bar) => ChartInfo.PriceChartContainer.GetXByBar(Math.Clamp(bar, 0, LastBar), true);
    private int Y(decimal price) => ChartInfo.PriceChartContainer.GetYByPrice(price, false);
    private static int A(int pct) => Math.Clamp((int)Math.Round(Math.Clamp(pct, 0, 100) * 2.55), 0, 255);

    private Color GroupColor(KeyLevelGroup g) => g switch
    {
        KeyLevelGroup.Asia => AsiaColor,
        KeyLevelGroup.London => LondonColor,
        KeyLevelGroup.NewYork => NewYorkColor,
        KeyLevelGroup.Daily => DailyColor,
        KeyLevelGroup.Weekly => WeeklyColor,
        KeyLevelGroup.Monthly => MonthlyColor,
        KeyLevelGroup.Prev4H => H4Color,
        _ => OpensColor,
    };

    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        if (_history is null || CurrentBar <= 1) return;
        try
        {
            Draw(context);
        }
        catch (Exception e)
        {
            this.LogError($"KeyLevels: render error: {e.Message}");
        }
    }

    private void Draw(RenderContext ctx)
    {
        var oldest = LastBar - Math.Max(0, HistoryDays) * 1440;
        var width = Math.Clamp(LineWidth, 1, 5);
        var labels = new List<(int Y, decimal Price, string Text, Color Col)>();

        foreach (var s in _history.Segments)
        {
            var isCurrent = s.EndBar is null;
            if (!isCurrent && (HistoryDays <= 0 || s.EndBar < oldest)) continue;

            var x1 = X(s.StartBar);
            var x2 = isCurrent && ExtendRight ? ChartArea.Right : X(s.EndBar ?? LastBar);
            if (x2 < ChartArea.Left || x1 > ChartArea.Right) continue;
            var y = Y(s.Price);
            if (y < ChartArea.Top - 2 || y > ChartArea.Bottom + 2) continue;

            var lineA = A(LineOpacity);
            if (!isCurrent) lineA = lineA * Math.Clamp(PastOpacity, 0, 100) / 100;
            var col = Color.FromArgb(lineA, Color.FromArgb(255, GroupColor(s.Group)));
            var pen = new RenderPen(col, width);

            if (s.Developing)
            {
                for (var x = x1; x < x2; x += 8) ctx.DrawLine(pen, x, y, Math.Min(x + 4, x2), y);
            }
            else
            {
                ctx.DrawLine(pen, x1, y, Math.Max(x1 + 1, x2), y);
            }

            if (isCurrent && ShowLabels)
            {
                var text = ShowPriceInLabel ? $"{s.Name} {s.Price:0.00}" : s.Name;
                labels.Add((y, s.Price, text, Color.FromArgb(A(LabelOpacity), Color.FromArgb(255, GroupColor(s.Group)))));
            }
        }

        if (labels.Count == 0) return;

        // Merge labels for levels at (nearly) the same price so names don't print on top of each other.
        var tick = InstrumentInfo?.TickSize ?? 0.25m;
        if (tick <= 0) tick = 0.25m;
        var tol = Math.Max(0, MergeTicks) * tick;
        var merged = new List<(int Y, decimal Price, string Text, Color Col)>();
        foreach (var l in labels.OrderBy(l => l.Price))
        {
            if (merged.Count > 0 && Math.Abs(merged[^1].Price - l.Price) <= tol)
            {
                var m = merged[^1];
                var name = ShowPriceInLabel ? l.Text[..l.Text.LastIndexOf(' ')] : l.Text;
                var mText = ShowPriceInLabel ? m.Text.Insert(m.Text.LastIndexOf(' '), " / " + name) : m.Text + " / " + name;
                merged[^1] = (m.Y, m.Price, mText, m.Col);
            }
            else merged.Add(l);
        }

        foreach (var l in merged)
            ctx.DrawString(l.Text, Font, l.Col, ChartArea.Right - 8 - l.Text.Length * 6, l.Y - 13);
    }
}
