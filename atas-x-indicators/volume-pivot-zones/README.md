# Volume Pivot Zones

An ATAS X indicator that turns high-volume swing points into support and resistance zones, tracks the order flow in each one, and alerts when a zone breaks or is retested.

## What it does

- **Finds pivots:** a swing high or low becomes a zone only if its volume clears a multiple of the moving average (defaults: 65 bars each side, 1.2x a 90-bar average)
- **Draws the zone:** from the edge of the pivot candle's body outward by one ATR, rounded to the tick
- **Tracks each zone:** state (fresh, retested, broken), retest count, and the running volume delta since it formed
- **Alerts** on breakouts that the bar's delta agrees with, on retests of a broken zone from the other side, and on rejections at an active zone. Alerts only fire in the 8:00 to 10:00 AM ET window.
- **Lists active zones** in a corner panel

## Architecture

| Folder | Responsibility |
|---|---|
| `VolumePivotZones.Core/` | All zone logic. No ATAS types, so it runs and is tested on any machine. |
| `VolumePivotZones/` | The ATAS layer: feeds in closed bars, draws, and sends alerts. |
| `VolumePivotZones.Core.Tests/` | 18 xUnit tests covering pivots, ATR, breakouts, retests, alert rules, and zone limits. |

Only closed bars reach the engine, and a pivot is confirmed only after the full lookback has passed, so zones don't repaint.

## Usage

```bash
dotnet test VolumePivotZones.Core.Tests      # works without ATAS
dotnet build VolumePivotZones -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy `VolumePivotZones.dll` and `VolumePivotZones.Core.dll` into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a 1-minute chart.

## Credit

The zone, retest, and per-zone delta behavior is adapted from BigBeluga's TradingView script [High Volume Pivot Support & Resistance Zones](https://www.tradingview.com/script/AFbHxgBM-High-Volume-Pivot-Support-Resistance-Zones-BigBeluga/). That script's own license applies to the ideas and logic taken from it. This version is a C# implementation with a separate tested core, real order-flow delta from ATAS, and its own alert rules.

## Tech

C#, .NET 10, ATAS X indicator API, xUnit
