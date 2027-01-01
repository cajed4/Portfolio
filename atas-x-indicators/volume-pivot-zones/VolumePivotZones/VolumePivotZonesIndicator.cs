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
using VolumePivotZones.Core;

namespace VolumePivotZones;

public enum PanelCorner { TopLeft, TopRight, BottomLeft, BottomRight }

// This indicator only
// detects and alerts on volume-pivot breakouts -- it never trades. All math (zone
// detection, CVD, the breakout signal) lives in VolumePivotZones.Core, with zero ATAS
// types in it, so it runs and is unit-tested completely outside this platform; this file
// is only the ATAS wiring: feeding closed bars in, drawing, and alerting.
[DisplayName("Volume Pivot Zones")]
[Category("Custom")]
public class VolumePivotZonesIndicator : Indicator
{
    // ATAS candle.Time is UTC; the Core engine takes ET
    // directly so it stays timezone-agnostic and the 8-10am window check in Core is a
    // plain TimeSpan comparison.
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

    private PivotZoneEngine _engine;
    private bool _settingsDirty = true;
    private int _lastClosedBar = -1;

    [Display(Name = "Pivot lookback (bars)", GroupName = "Zones", Order = 10,
        Description = "Bars required on EACH side of a bar for it to count as a structural " +
                      "high/low. A pivot isn't confirmed until this many bars after it forms. " +
                      "65 matches the reference config.")]
    public int PivotLookback { get; set; } = 65;

    [Display(Name = "Volume MA length (bars)", GroupName = "Zones", Order = 20,
        Description = "A pivot bar's volume must exceed Volume multiplier x the simple " +
                      "moving average of volume over this many bars. 90 matches the reference " +
                      "config.")]
    public int VolMa { get; set; } = 90;

    [Display(Name = "Volume multiplier", GroupName = "Zones", Order = 25,
        Description = "How many multiples of the volume MA a pivot bar's own volume must " +
                      "clear to qualify. 1.2 matches the reference config" +
                      ". Lower = more (and weaker) pivots.")]
    public double VolMult { get; set; } = 1.2;

    [Display(Name = "Zone height (x ATR)", GroupName = "Zones", Order = 30,
        Description = "Zone = from the pivot bar's BODY edge outward by this many ATRs (Wilder ATR 100). " +
                      "1.0 matches the reference config: resistance [body top, body top + ATR], " +
                      "support [body bottom - ATR, body bottom].")]
    public double ZoneAtrMultiple { get; set; } = 1.0;

    [Display(Name = "Max zones shown", GroupName = "Display", Order = 50,
        Description = "Caps how many zone boxes stay on the chart at once.")]
    public int MaxZonesShown { get; set; } = 12;

    [Display(Name = "Max zone box width (bars)", GroupName = "Display", Order = 60,
        Description = "Caps how many bars wide a zone box is drawn -- without a cap, every " +
                      "box (even old/broken ones) stretches all the way to the current bar.")]
    public int MaxZoneBoxWidthBars { get; set; } = 80;

    [Display(Name = "Panel position", GroupName = "Display", Order = 70,
        Description = "Which corner of the chart the zone-list panel is drawn in.")]
    public PanelCorner PanelPosition { get; set; } = PanelCorner.TopRight;

    // Muted versions of plain Color.Red/Color.Blue, so they stay readable over candles.
    private static readonly Color ResistanceColor = Color.FromArgb(255, 198, 90, 90);
    private static readonly Color SupportColor = Color.FromArgb(255, 90, 140, 200);

    public VolumePivotZonesIndicator() : base(true)
    {
        DenyToChangePanel = true;
        EnableCustomDrawing = true;
        SubscribeToDrawingEvents(DrawingLayouts.Final | DrawingLayouts.LatestBar);
    }

    protected override void OnCalculate(int bar, decimal value)
    {
        if (bar == 0)
        {
            _settingsDirty = true;
            _lastClosedBar = -1;
        }

        if (_settingsDirty)
        {
            _engine = new PivotZoneEngine(new PivotZoneSettings
            {
                VolMa = VolMa,
                VolMult = VolMult,
                ZoneAtrMultiple = ZoneAtrMultiple,
                MaxZonesShown = MaxZonesShown,
                PivotLookback = PivotLookback,
            });
            _settingsDirty = false;
        }

        // OnCalculate is called repeatedly for the live forming bar (bar == CurrentBar-1)
        // as it updates tick by tick, but is never re-invoked for an older bar once a new
        // one opens. So a bar's true close is only ever observed the first time we see
        // the index past it -- this loop processes every bar that has become closed since
        // we last checked, one at a time, both during historical catch-up and live.
        var lastClosedAvailable = bar == CurrentBar - 1 ? bar - 1 : bar;
        for (var i = _lastClosedBar + 1; i <= lastClosedAvailable; i++)
        {
            ProcessClosedBar(i);
            _lastClosedBar = i;
        }
    }

    private void ProcessClosedBar(int bar)
    {
        var candle = GetCandle(bar);
        var timeEt = TimeZoneInfo.ConvertTimeFromUtc(candle.Time, Eastern);

        var vpBar = new Bar(timeEt, candle.Open, candle.High, candle.Low, candle.Close, candle.Volume, candle.Delta);

        IReadOnlyList<BreakoutSignal> breakouts;
        IReadOnlyList<FlipRetestSignal> flipRetests;
        IReadOnlyList<HoldRejectionSignal> holdRejections;
        try
        {
            (breakouts, flipRetests, holdRejections) = _engine.OnBarClose(vpBar);
        }
        catch (Exception e)
        {
            this.LogError($"VolumePivotZones: engine error at bar {bar}: {e.Message}");
            return;
        }

        foreach (var sig in breakouts)
        {
            if (!sig.ShouldAlert) continue;

            var dirWord = sig.Direction == BreakoutDirection.Up ? "Breakout long" : "Breakout short";
            var message = $"{InstrumentInfo?.Instrument} {dirWord} @ {sig.ClosePrice} " +
                           $"volRatio={sig.Zone.VolumeRatio:F2} CVD agrees";

            AddAlert(string.Empty, InstrumentInfo?.Instrument ?? string.Empty, message,
                sig.Direction == BreakoutDirection.Up ? Color.DarkGreen : Color.DarkRed,
                Color.White);
        }

        foreach (var flip in flipRetests)
        {
            if (!flip.ShouldAlert) continue;

            var roleWord = flip.Zone.Kind == ZoneKind.Resistance
                ? "flipped resistance (now support)"
                : "flipped support (now resistance)";
            var message = $"{InstrumentInfo?.Instrument} Flip retest @ {flip.Price} on {roleWord}";

            AddAlert(string.Empty, InstrumentInfo?.Instrument ?? string.Empty, message,
                Color.DarkOrange, Color.White);
        }

        foreach (var hold in holdRejections)
        {
            if (!hold.ShouldAlert) continue;

            var zoneWord = hold.Zone.Kind == ZoneKind.Resistance ? "resistance" : "support";
            var message = $"{InstrumentInfo?.Instrument} Hold rejection @ {hold.Price} on {zoneWord} zone";

            AddAlert(string.Empty, InstrumentInfo?.Instrument ?? string.Empty, message,
                Color.Goldenrod, Color.Black);
        }
    }

    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        if (_engine is null || CurrentBar <= 0) return;

        DrawZones(context);
        DrawPanel(context);
    }

    private void DrawZones(RenderContext context)
    {
        var lastBar = CurrentBar - 1;
        var widthCapBars = Math.Max(1, MaxZoneBoxWidthBars);

        foreach (var zone in _engine.DisplayedZones)
        {
            var rightBar = Math.Min(lastBar, zone.PivotBarIndex + widthCapBars);

            var x1 = ChartInfo.PriceChartContainer.GetXByBar(zone.PivotBarIndex, true);
            var x2 = ChartInfo.PriceChartContainer.GetXByBar(rightBar, false);
            if (x2 <= x1) continue;

            var yTop = ChartInfo.PriceChartContainer.GetYByPrice(zone.Top, false);
            var yBottom = ChartInfo.PriceChartContainer.GetYByPrice(zone.Bottom, false);

            var rect = new Rectangle(x1, yTop, x2 - x1, Math.Max(1, yBottom - yTop));
            var borderColor = zone.Kind == ZoneKind.Resistance ? ResistanceColor : SupportColor;

            // Low fill alpha so the candles stay visible under the boxes.
            var fill = zone.State switch
            {
                ZoneState.Broken => Color.FromArgb(18, Color.Gray),
                ZoneState.Retested => Color.FromArgb(32, borderColor),
                _ => Color.FromArgb(22, borderColor),
            };

            context.FillRectangle(fill, rect);
            context.DrawRectangle(new RenderPen(borderColor), rect);

            var label = zone.State switch
            {
                ZoneState.Broken => "Broken",
                ZoneState.Retested => "Retested",
                _ => zone.Kind == ZoneKind.Resistance ? "Resistance" : "Support",
            };
            var font = new RenderFont("Arial", 9);
            context.DrawString(label, font, borderColor, x1 + 2, yTop + 2);
            // Per-zone running CVD since formation (BigBeluga's cumResDelta/cumSupDelta
            // label, informational only -- doesn't gate the breakout alert yet).
            context.DrawString($"CVD: {zone.CvdSinceFormation:F0}", font, borderColor, x1 + 2, yTop + 14);
            // The pivot bar's own raw volume (BigBeluga's "Vol: ..." label).
            context.DrawString($"Vol: {zone.PivotVolume:N0}", font, borderColor, x1 + 2, yTop + 26);
        }
    }

    private void DrawPanel(RenderContext context)
    {
        const int padX = 10, padY = 10, rowH = 16, colW = 70;

        var zones = _engine.ActiveZones.OrderByDescending(z => z.PivotBarIndex).Take(MaxZonesShown).ToList();
        var panelWidth = colW * 6;
        var panelHeight = rowH * (zones.Count + 2);

        var originX = PanelPosition is PanelCorner.TopLeft or PanelCorner.BottomLeft
            ? ChartArea.Left + padX
            : ChartArea.Right - panelWidth - padX;
        var originY = PanelPosition is PanelCorner.TopLeft or PanelCorner.TopRight
            ? ChartArea.Top + padY
            : ChartArea.Bottom - panelHeight - padY;

        context.FillRectangle(Color.FromArgb(180, Color.Black),
            new Rectangle(originX, originY, panelWidth, panelHeight));

        var font = new RenderFont("Arial", 9);

        context.DrawString("Price", font, Color.White, originX + 4, originY + 4);
        context.DrawString("VolX", font, Color.White, originX + colW, originY + 4);
        context.DrawString("Retests", font, Color.White, originX + colW * 2, originY + 4);
        context.DrawString("CVD", font, Color.White, originX + colW * 3, originY + 4);
        context.DrawString("Vol", font, Color.White, originX + colW * 4, originY + 4);
        context.DrawString("Kind", font, Color.White, originX + colW * 5, originY + 4);

        var cvdBias = _engine.CvdBiasOverLastBars(20);
        var biasWord = cvdBias > 0 ? "up" : cvdBias < 0 ? "down" : "flat";
        context.DrawString($"Chart CVD {biasWord} ({_engine.Cvd:F0})", font, Color.White,
            originX + 4, originY + rowH);

        var y = originY + rowH * 2;
        foreach (var zone in zones)
        {
            var price = zone.Kind == ZoneKind.Resistance ? zone.Top : zone.Bottom;
            context.DrawString(price.ToString("F2"), font, Color.White, originX + 4, y);
            context.DrawString(zone.VolumeRatio.ToString("F2"), font, Color.White, originX + colW, y);
            context.DrawString(zone.RetestCount.ToString(), font, Color.White, originX + colW * 2, y);
            context.DrawString(zone.CvdSinceFormation.ToString("F0"), font, Color.White, originX + colW * 3, y);
            context.DrawString(zone.PivotVolume.ToString("N0"), font, Color.White, originX + colW * 4, y);
            context.DrawString(zone.Kind.ToString(), font, Color.White, originX + colW * 5, y);
            y += rowH;
        }
    }
}
