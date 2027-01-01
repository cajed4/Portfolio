# Absorption Zones

An ATAS X indicator that finds absorption and exhaustion on the 1-minute footprint, boxes each one as a zone, and labels the key levels it sits on.

## How it works

- **Absorption:** heavy aggressive volume at the candle's extreme, with the delta on that side and no follow-through
- **Exhaustion:** a real push that reaches a new extreme on thin volume, with fading aggression or a delta divergence
- **Level filter:** compares each zone with value areas (session, prior day, weekly, 4-hour, 1-hour, 15-minute), session opens, prior highs and lows, and VWAP
- **Zone life:** tracks each zone as active, broken, or expired
- **Research log:** writes every candidate to CSV, including the ones the filter rejected, with how price behaved afterward

It can also show options gamma levels from the Gexbot API. This is off by default and needs your own API key, entered in the indicator's settings. No key is stored in this code.

Detection only: no entries, stops, targets, or sizing.

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart.

## Tech

C#, .NET 10, ATAS X indicator API, async HTTP with JSON parsing
