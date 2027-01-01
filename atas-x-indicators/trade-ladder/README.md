# Trade Ladder

An ATAS X indicator that shows the most contracts you can take for a given stop without going over your maximum risk.

```
contracts = floor( max risk / (stop distance x $ per point + commission) ), capped at max contracts
```

![Trade Ladder sizing a long with the stop locked below price](./screenshot.png)

*A stop 16.25 points below price fits 7 contracts, for a maximum loss of $227.50.*

![Trade Ladder sizing a short with the stop locked above price](./screenshot-short.png)

*A wider stop, 60.5 points above price, fits only 2. These are planned stops, not real trades.*

## Using it

- **Hover** where the stop would go and the size updates live
- **Click** to lock the stop there; **drag** the line to move it; **double-click** to unlock
- **In a trade,** the size uses your real average fill, and the lock clears when you go flat
- **Panel:** drag it anywhere, or snap it to a corner

## Settings

Every option in the settings window can be changed, including:

- **Sizing:** maximum risk per trade, the most contracts allowed, the dollar value per point, and commission
- **Display:** the panel's corner and the size of the text

## Design

Built to add no lag to a live chart: no per-bar work, no history loops, no timers, and no disk or network use. The text is rebuilt only when the stop, the price tick, the position, or a setting changes.

Display only: it never places, moves, or cancels orders.

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart.

## Tech

C#, .NET 10, ATAS X indicator and rendering API
