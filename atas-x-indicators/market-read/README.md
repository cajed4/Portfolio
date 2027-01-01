# Market Read

An ATAS X indicator that reads the market top-down on a Nasdaq futures chart: what kind of market it is, which way it leans, where price sits against value, and which levels matter next.

![Market Read levels on a one-minute Nasdaq futures morning](./screenshot.png)

*Session opens, highs and lows, and value area levels, with matching prices merged into one label. The strip along the bottom is the regime: yellow is Unclear, gray is Chop, and an outline is Forming.*

![Market Read levels on the afternoon chart](./screenshot-afternoon.png)

*The afternoon, with the hourly and weekly value levels price was trading between.*

## What it does

- **Regime:** labels the market Trend, Range, Chop, Unclear, or Forming from seven measures, including efficiency, value overlap, and cumulative delta. A new label must hold for three closes before it shows.
- **Direction:** four checks vote on a long or short bias, and the panel names the level that would flip it
- **Location:** shows whether price is inside or outside value, with high and low volume areas and unfinished levels
- **Ideas:** draws boxes where a strong level and order-flow behavior line up, with the evidence listed as yes or no
- **Panel and logs:** a draggable, collapsible panel, plus CSV logs for checking the reads later

Display only: it never places, moves, or cancels orders.

## Settings

Every option in the settings window can be changed, including:

- **Regime, direction, and ideas:** how many of the seven measures must agree, how long a new regime must hold, and the scores an idea needs
- **Levels and order flow:** value area size, which levels to track, and what counts as a big trade or an imbalance
- **Display:** show or hide the panel, idea boxes, regime strip, zones, and levels, plus font size and panel opacity
- **Gamma and logs:** both optional

## Architecture

| Folder | Responsibility |
|---|---|
| `MarketRead.Core/` | All the logic. No ATAS types, so it runs and is tested on any machine. |
| `MarketRead/` | The ATAS layer: feeds in closed 1-minute footprint bars, draws, and writes the logs. |
| `MarketRead.Core.Tests/` | A test runner with no outside packages: 124 checks. It can also replay a 1-minute CSV. |

## Usage

```bash
dotnet run --project MarketRead.Core.Tests -c Release      # works without ATAS
dotnet build MarketRead -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy `MarketRead.dll` and `MarketRead.Core.dll` into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a 1-minute NQ or MNQ chart with at least 11 days loaded.

Gamma levels are optional. They come from the Gexbot API and need your own key, entered in the indicator's settings. No key is stored in this code.

## Limits

The thresholds are starting values and still need tuning. On plain 1-minute data without order flow or gamma, the regime reads Unclear most of the time.

## Tech

C#, .NET 10, ATAS X indicator and rendering API
