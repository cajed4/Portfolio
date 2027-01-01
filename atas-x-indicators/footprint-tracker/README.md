# Footprint Tracker

An ATAS X indicator for footprint charts. It marks swing highs and lows where a push stopped, explains why, and then follows whether that price holds.

![Absorption marks on a one-minute Nasdaq futures chart, with the details of one mark open](./screenshot.png)

*Each yellow mark is a low or high where heavy trading failed to move price further. The line shows how long that price held.*

![Footprint close-up of an absorption mark](./screenshot-absorbed.png)

*The same mark up close: 1,597 contracts sold into the low, 2.9 times normal, and price stopped falling.*

![Footprint close-up of an exhaustion mark](./screenshot-exhausted.png)

*An exhaustion mark: only 577 contracts sold into the low, against 1,391 in the strongest push of the same move.*

## What it marks

- **Absorption (yellow):** one side pushed into the high or low much harder than normal, or with one very large trade, and price stopped anyway
- **Exhaustion (blue):** price still made the high or low, but with half or less of the contracts seen earlier in the same move

Dashed marks are still forming and can disappear. Solid marks are confirmed and never move; they fade if price closes past them. Hovering over a mark shows exactly why it is there.

## Settings

Every option in the settings window can be changed, including:

- **What to track:** absorption, exhaustion, or both, and whether to mark them only at key levels
- **How strict:** how heavy or thin a push has to be, how far price must close back, and how many candles count as normal
- **Display:** labels, hold lines, marks that broke, the status box, font size, and colors
- **Alerts:** on or off, with your own sound file

## Design

- **Engine separate from the platform:** the detection classes use no ATAS types, so the logic can be run and tested on its own
- **Relative thresholds:** "heavy" and "thin" are measured against recent candles on the same chart, so it adapts between NQ and MNQ and between day and night sessions
- **Large trades** come from ATAS's cumulative trade feed
- **Key levels:** each mark can name the level it happened at, such as a session open or a value area edge

Built for 1- to 3-minute footprint charts. Display only: it gives no entries, stops, or targets.

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart.

## Tech

C#, .NET 10, ATAS X indicator API
