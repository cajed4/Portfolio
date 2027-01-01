# Volume Pivot Zones (Graded)

An ATAS X indicator that turns high-volume swing points into support and resistance zones, then grades each one A, B, or C by how much supports it on the chart.

![Graded zones on a Nasdaq futures chart](./screenshot.png)

*Each label shows the grade, score, relative volume, and the key levels nearby. The plain horizontal lines are not part of the indicator.*

## What it does

- **Finds pivots:** a swing high or low becomes a zone when its volume clears a multiple of the average (defaults: 30 bars each side, 1.2x a 90-bar average)
- **Draws the zone:** from the edge of the pivot candle's body outward by one ATR, with a running volume-delta line inside the box
- **Tracks it:** fresh, held, or broken. A broken zone flips color, and ended zones stay on the chart, faded.
- **Grades it** out of 7, updating live:

| Factor | Points | Based on |
|---|---|---|
| Volume | 0 to 2 | How far the pivot bar's volume beat the average |
| Confluence | 0 to 2 | Key levels inside or near the zone |
| Stacking | 0 to 2 | Other volume pivots in the same area |
| Delta | 0 to 1 | Whether order flow since the pivot shows the zone being defended |

A is 5 or more, B is 3 or 4, and C is 2 or less. Every threshold can be changed, and an alert can fire on new A-grade zones. A grade describes what is on the chart. It is not a prediction.

The project also builds **Key Levels**, a second indicator that draws the session, daily, weekly, monthly, and 4-hour levels from the same engine.

## Architecture

| Folder | Responsibility |
|---|---|
| `VolumePivotGrades.Core/` | All pivot, grading, key-level, and value-area logic. No ATAS types, so it runs and is tested on any machine. |
| `VolumePivotGrades/` | The ATAS layer: feeds in closed bars and footprint data, and draws. |
| `VolumePivotGrades.Core.Tests/` | A test runner with no outside packages: 30 checks. |

Levels that are still forming never count toward a grade, because a pivot would always sit on the high or low it just made.

## Usage

```bash
dotnet run --project VolumePivotGrades.Core.Tests      # works without ATAS
dotnet build VolumePivotGrades -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy `VolumePivotGrades.dll` and `VolumePivotGrades.Core.dll` into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a 1-minute chart.

## Credit

The zone shape, color flip, and per-zone delta line are adapted from BigBeluga's TradingView script [High Volume Pivot Support & Resistance Zones](https://www.tradingview.com/script/AFbHxgBM-High-Volume-Pivot-Support-Resistance-Zones-BigBeluga/). That script's own license applies to the ideas and logic taken from it. The grading, key levels, and value areas are separate additions in this C# version.

## Tech

C#, .NET 10, ATAS X indicator and rendering API
