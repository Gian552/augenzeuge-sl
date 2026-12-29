# Augenzeuge

A plugin for SCP: Secret Laboratory that helps you catch cheaters.

- Shows a small color pattern to staff in Overwatch, so clips can be checked on [augenzeuge-sl.de](https://augenzeuge-sl.de).
- Tells your staff when a confirmed cheater joins. It **never** kicks or bans anyone.

Needs SCP:SL 15.0 (Public Beta 2) with LabAPI 2.0.

## Install

1. Download `Augenzeuge.dll` from the [releases](https://github.com/Gian552/augenzeuge-sl/releases).
2. Put it in the plugin folder (replace `7777` with your port):
   - Linux: `~/.config/SCP Secret Laboratory/LabAPI/plugins/7777/`
   - Windows: `%AppData%\SCP Secret Laboratory\LabAPI\plugins\7777\`
3. Restart the server and run `augenzeuge status` in the console.

It connects by itself. There is no account or code to set up.

## Report a cheater

Record the player in Overwatch with the HUD on, then upload the uncut clip at [augenzeuge-sl.de/report](https://augenzeuge-sl.de/report).

## Settings

In the plugin's `config.yml`:

| Setting | Default | What it does |
|---|---|---|
| `marker_scale` | `1` | Size of the pattern, 0.75 to 1.5 |
| `report_on_join` | `true` | Tell the staff when a confirmed cheater joins |
| `include_dummies` | `false` | For testing only |

Run `augenzeuge reload` after a change.

## Build

You need the [.NET SDK](https://dotnet.microsoft.com/download) and the game or server files. Run this in the folder with `Augenzeuge.csproj`:

```
dotnet build -c Release -o bin "-p:BackendUrl=https://augenzeuge-sl.de" "-p:Managed=/path/to/SCPSL_Data/Managed"
```

Replace the path with your own `SCPSL_Data/Managed` folder. The finished plugin is `bin/Augenzeuge.dll`.

`BackendUrl` is the website the plugin connects to. Without it, the plugin uses `http://127.0.0.1:8420` for local testing.

`backend.pub` has to match the key of the website, so leave it as it is unless you run your own.

## Privacy

The plugin sends data such as names, SteamIDs and kills to the website. Tell your players and link to the [privacy page](https://augenzeuge-sl.de/privacy).

Not affiliated with Northwood Studios.
