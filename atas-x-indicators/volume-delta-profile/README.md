# Volume + Delta Profile

An ATAS X indicator that draws volume and delta back to back at every price. Total volume grows to the right of a center line, and delta (aggressive buying minus selling) grows to the left, so you can see where trading happened and which side pushed.

![Volume and delta profile of the current hour on a Nasdaq futures chart](./screenshot.png)

*Volume grows to the right of the center line, with the value area in blue. Delta grows to the left, green for buying and red for selling.*

![Hourly profiles across a trading day](./screenshot-hourly.png)

*One profile per hour, with each one's key levels carried forward.*

## What it does

- **Choose the period:** day and overnight sessions split, full day, day session only, week, blocks from 5 minutes to 4 hours, or a custom length
- **Marks the key prices:** point of control (the busiest price), value area high and low (70% of volume by default), and the row with the largest delta
- **Carries levels forward:** extends the previous profile's levels, plus the overnight high and low during the day session
- **Shows the live profile:** the current period updates as it forms
- **Side profile:** optionally pins one profile to the edge of the chart, built from the visible range, the current day, or the current session
- **Settings:** every option in the settings window can be changed, including row size, widths, colors, opacity, and labels

Display only: it never places, moves, or cancels orders.

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart.

## Credit

The back-to-back layout is modeled on the "Delta and Total Volume" profile mode in Deep Charts. This is a separate C# version for ATAS X.

## Tech

C#, .NET 10, ATAS X indicator and rendering API
