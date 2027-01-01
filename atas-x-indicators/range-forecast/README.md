# Range Forecast

An ATAS X indicator that estimates how far price is likely to travel in the next 60 minutes, in either direction. It answers one question: does this target fit this hour?

## How it works

- **Input:** how much price moved over the last 30 minutes, divided by the 14-day average true range
- **Model:** a lookup table of outcome percentiles for each level of recent movement, with separate tables for the Asia and New York sessions
- **Output:** a range band on the chart and the chance of reaching each target you enter
- **Self-check:** scores its own recent forecasts against what happened and shows the coverage in the panel, with a CSV log

The table was built on 2020 to 2023 data and tested on 2024 to 2026 data it had not seen. In that test the rank correlation between forecast and outcome was 0.77 for Asia and 0.66 for New York, and the 25, 50, 75, and 90% lines held within about 3 percentage points. The market data itself is not included.

It says nothing about direction.

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart.

## Tech

C#, .NET 10, ATAS X indicator API
