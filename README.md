# Yeelight Client

Controls Yeelight bulbs and light strips from the Windows notification area (tray).

* **Click the tray icon** for a panel with all lights: on/off, brightness, white temperature and color.
* **Right-click it** for all on, all off, presets, settings and exit.
* **Presets** store a light you like. Save one in the panel, rename it in the settings.
* **Keyboard shortcuts** work in every program: all lights on or off, brighter, dimmer, or a preset. If no light is online, a shortcut looks for one first.
* Changes made elsewhere, for example in the phone app, show up right away.

## Setup

1. Turn on **LAN Control** for each bulb in the Yeelight phone app. Without it, a bulb does not answer to this app.
2. The PC and the bulbs must be on the same network.
3. Start the app. Bulbs are found automatically. If one is not, add it by IP address in the settings.

Windows may hide the icon behind the arrow in the tray. Drag it onto the taskbar to keep it visible.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```
dotnet publish YeelightClient -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

This creates `publish\YeelightClient.exe`. To run it, a PC needs the .NET 10 Desktop Runtime.

## Development

```
dotnet test
```

`FakeBulb` pretends to be a bulb, so the app can be tried without one:

```
dotnet run --project FakeBulb -- 55501 "Desk lamp" color
dotnet run --project YeelightClient -- --data .\testdata --no-search --verbose
```

Then add `127.0.0.1:55501` in the settings.

| Option | Effect |
|---|---|
| `--data FOLDER` | Keeps settings and log in this folder instead of the user profile |
| `--no-search` | Does not look for bulbs on the network |
| `--verbose` | Also logs timings |

Settings are stored in `%AppData%\YeelightClient\settings.json`, the log in `%LocalAppData%\YeelightClient\log.txt`.

The bulb protocol is described in [Yeelight_Inter-Operation_Spec.pdf](Yeelight_Inter-Operation_Spec.pdf). A bulb accepts at most
60 commands per minute on one connection, which is why slider movement is sent in steps with a fade in between.
