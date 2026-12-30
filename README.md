# GG1MapChooser 2.1.0

GG1MapChooser lets players nominate maps, vote for the next map and request an early change on a Counter-Strike 2 server. Administrators can also set the next map, choose a map pool or start a vote. It runs on CounterStrikeSharp.

**Start with the server ZIP and the built-in WASD menu.** You can run your first vote without a Workshop addon. Upgrading from [2.0.0](#upgrade-from-200) or [1.8.1](#upgrade-from-181)?

[First installation](#first-installation) · [First vote](#run-your-first-vote) · [Map list](#edit-the-map-list) · [Automatic voting](#choose-when-to-vote) · [Panorama](#optional-panorama-menus) · [Commands](#commands) · [Troubleshooting](#troubleshooting) · [All settings](docs/configuration.md)

## First installation

### 1. Check the server

You need access to the server files and the **server console** in your hosting panel or server terminal. The console in the game on your PC is the **client console**.

1. Run `meta list` in the server console. Look for CounterStrikeSharp.
2. If it is missing, follow the [CounterStrikeSharp installation guide](https://docs.cssharp.dev/docs/guides/getting-started.html). It covers Metamod:Source and the **with-runtime** package for a first installation.
3. This release targets .NET 10 and `CounterStrikeSharp.API 1.0.381`. You only need the .NET SDK if you plan to compile the plugin yourself.

### 2. Download and copy the files

Open [GitHub Releases](https://github.com/ssypchenko/GG1MapChooser/releases) and expand **Assets** under v2.1.0.

| Download | When to use it |
| --- | --- |
| `GG1MapChooser.2.1.0.zip` | Every server. Includes the compiled plugin, shared API, Newtonsoft.Json, translations, starter settings and examples. |
| `GG1MapChooser.Panorama.2.1.0.zip` | Optional source files for your own CS2 addon. |
| GitHub’s **Source code** downloads | For developers who want to build from source. |

1. Stop the server. Unpack the server ZIP **on your computer**.
2. Find the server’s existing `game/csgo/` directory. It contains `gameinfo.gi`, `addons/` and `cfg/`. Some hosts show this directory as the top level.
3. Copy the **contents** of the extracted `csgo/` into that directory. Merge the folders. If your host asks to replace an entire folder, cancel and transfer the files individually. Back up any matching files first, especially shared libraries used by other plugins.
4. Keep `examples/` and the documentation on your computer. The starter settings are already in the correct places inside `csgo/`.

Check the paths below. There should be only **one** `csgo/` in each path. Keep capitalisation exactly as shown, particularly on Linux.

```text
game/csgo/
├── cfg/
│   └── GGMCmaps.json
└── addons/counterstrikesharp/
    ├── plugins/GG1MapChooser/
    │   ├── GG1MapChooser.dll
    │   ├── GG1MapChooser.deps.json
    │   └── lang/                     (five language files)
    ├── shared/
    │   ├── ggmcAPI/ggmcAPI.dll
    │   └── Newtonsoft.Json/Newtonsoft.Json.dll
    └── configs/plugins/GG1MapChooser/
        ├── GG1MapChooser.json
        └── NextMapMessage.json
```

The tree shows the main files. Keep the accompanying `.deps.json` and `.pdb` files in their supplied folders. Install just one shared copy of `ggmcAPI.dll`.

### Run your first vote

1. Start the server. Look for `GG1_MapChooser` and `v2.1.0` in the plugin list or start-up log. Check for map list errors too.
2. Run `mapweights` in the **server console**. With the starter list you should see eight map names and their weights.
3. Join the server as a player. Type `nominate` in **game chat** and choose a map. With the default bindings, **W / S** move, **E** selects, **A** goes back and **R** closes the menu.
4. Run the following command in the **server console** on a test server. It starts a real 30-second vote.

```text
ggmc_mapvote_start 30
```

5. Vote in the game. When voting finishes, type `nextmap` in chat. With the starter settings the winner becomes the next map and the current map continues. If nobody votes for a map, the plugin picks one from the ballot.

The starter profile leaves automatic end-of-map voting off. It also disables random changes on start-up, random changes after the last player leaves and the legacy Workshop recovery option. Players can still request an early change with **RTV** (Rock the Vote). The initial delay is 90 seconds and the usual threshold is 60%. By default, a successful RTV starts a vote and changes the map after the result. Set `RTVSettings.MapChangeAfterRoundEnd` to `true` to finish the round first.

## Upgrade from 2.0.0

1. Stop the server and back up the plugin and configuration. Replace `csgo/addons/counterstrikesharp/plugins/GG1MapChooser/` with the directory from the server ZIP. Keep your existing settings, map list, shared libraries and Panorama addon.
2. Restart the server and check for `v2.1.0`. Try `!rtv` once during the initial delay. You should see one cooldown message. The same fix applies to `!rtm` on servers with pool voting enabled.
3. On a Workshop map, type `!mapinfo` in chat. Only you receive the ID, map code and title. The plugin reads [local Workshop metadata](docs/configuration.md#current-map-details) in the background when the map loads.

Existing settings retain the previous voting and extension behaviour. To let players finish the round after an RTV ballot, add `"MapChangeAfterRoundEnd": true` inside `RTVSettings`. The vote still opens as soon as enough players request it. The five-second changeover starts at the first round end after the result, even if another round began during voting.

To offer 12 extra rounds, merge these fields into your existing `VoteSettings` object.

```json
{
  "ExtendMapInVote": true,
  "ExtendMapTimeOrRounds": "rounds",
  "ExtendMapTimeRounds": 12
}
```

For example, a winning extension raises `mp_maxrounds` from 24 to 36. With unlimited rounds (`mp_maxrounds 0`), the option is hidden. The default `"time"` mode still uses `ExtendMapTimeMinutes`. Each mode changes only its own limit. `MaxExtendMapCount` applies to both.

## Upgrade from 1.8.1

1. Stop the server. Back up the current plugin directory, both shared library directories, `configs/plugins/GG1MapChooser/` and your `csgo/cfg/GGMCmaps.json`. Keep any existing `GG1MapPreviews.json` too.
2. Extract the new server ZIP locally. Copy the plugin directory, including `lang/`, and the supplied shared `ggmcAPI/` together. Review the shared Newtonsoft.Json version before replacing a copy used by other plugins. This package includes 13.0.4.
3. **Keep your existing map list, settings and Discord template.** Skip the archive’s `cfg/` and `configs/` on upgrade. Compare your settings with [the compiled defaults](examples/GG1MapChooser.defaults.json) and add the fields you want.
4. Restart and [test a vote](#run-your-first-vote). Check other plugins that use the shared API. Enable Panorama separately when your addon is ready.

Existing flat lists, named pools, WASD and chat menus still work. Empty menu modes use WASD. The old `VoteSettings.YesNoVotePanorama` key still controls the native CS2 yes/no vote when `YesNoCS2NativeVote` is absent. To migrate, rename the old key to `YesNoCS2NativeVote` and keep its Boolean value. The new key takes precedence.

To roll back, stop the server, restore the matching plugin, shared libraries and configuration from the same backup, then restart. Check any other plugins that now depend on the Panorama API before reverting the shared library.

## Edit the map list

Edit **`csgo/cfg/GGMCmaps.json`**. The starter [map list](examples/GGMCmaps.json) contains eight standard maps. Keep maps that your server can load. The plugin reads this file during start-up, so install it before loading the plugin.

Here is one complete entry in a flat list. Keep several entries in your real list so that recently played maps can be excluded.

```json
{
  "de_mirage": {
    "ws": false,
    "display": "Mirage",
    "mapid": "",
    "minplayers": 0,
    "maxplayers": 0,
    "weight": 1
  }
}
```

- `de_mirage` is the exact internal map name. `display` is the label players see. Use distinct labels, especially for chat and WASD menus.
- For a Workshop map, set `ws` to `true` and copy the digits after `id=` from the map’s Workshop page into `mapid` **inside quotes**. Use the individual map ID. An empty ID relies on the server being able to load the Workshop map by name.
- `minplayers` and `maxplayers` restrict eligibility. Zero removes the corresponding limit.
- A higher `weight` favours the map during random selection. Use `0` to exclude it from random selection or `-1` to use `OtherSettings.DefaultMapWeight`.

Use double quotes, no comments and no trailing commas. Save as UTF-8. Run `reloadmaps` in the server console between votes. Check for `Map file reloaded` and run `mapweights` again. If the file was missing or invalid at start-up, fix it and restart the server to complete initialisation.

## Choose when to vote

The main file is **`csgo/addons/counterstrikesharp/configs/plugins/GG1MapChooser/GG1MapChooser.json`**. Back it up first. For a new setup, choose **one** complete profile below and copy it to that path using the exact name `GG1MapChooser.json`. For an existing server, merge only the settings you want. Restart after changing plugin settings.

| Goal | Profile | What to expect |
| --- | --- | --- |
| First test or another plugin controls the match | [Starter](examples/GG1MapChooser.json) | Start votes manually, through RTV or with a server command. |
| Vote near the time limit | [Timed](examples/GG1MapChooser.timed.json) | Set a positive server time limit, for example `mp_timelimit 20` in minutes. A 25-second vote starts 60 seconds before the limit. GG1MapChooser handles the change. |
| Vote near the last round and let players choose a pool | [Rounds and pools](examples/GG1MapChooser.pools.json) | Set `mp_maxrounds` to at least 2, for example `24`. Also copy [the two-pool list](examples/GGMCmaps.pools.json) to `csgo/cfg/GGMCmaps.json`. Voting starts with two rounds or wins remaining. |
| Test custom menus | [Panorama](examples/GG1MapChooser.panorama.json) | Use after mounting the addon. This profile keeps manual timing and enables keyboard and mouse input. |

Use one automatic trigger at a time. Pool voting requires **exactly one** trigger and at least two non-empty pools. With the pool profile, type `rtm` in chat after the initial delay. Enough requests open a second vote to choose a pool. A tie keeps the current pool. Switching pools clears nominations and the pending next map.

See [all settings](docs/configuration.md) for smaller map lists on quiet servers, extensions, Discord messages and vote timing.

## Optional Panorama menus

Panorama adds a graphical ballot with up to five map cards, a countdown and optional vote totals. The **No Vote** and **Extend Map** buttons sit beside the cards. Each menu can be switched independently. The native CS2 yes/no vote works without this addon.

### Build your own addon

1. In **CS2 Workshop Tools** on Windows, create or open your addon. Extract the Panorama ZIP into `content/csgo_addons/<your_addon>/` so it contains `panorama/layout/custom_game/`.
2. Compile the layouts, styles and textures in Workshop Tools. Publish or update your own addon and configure your server to load it. Check that joining clients load the same version.
3. For the supplied placeholder, copy [GG1MapPreviews.json](examples/GG1MapPreviews.json) to `csgo/cfg/` beside the map list. For individual pictures, [generate a matching ZIP and JSON](#custom-map-pictures) before compiling.
4. In `GG1MapChooser.json`, change only `VoteSettings.EndMapVoteMenuMode` to `"panorama"` first. Restart, join and run `ggmc_mapvote_start 30` from the server console. Enable thumbnails with `MenuSettings.ShowMapThumbnails` when ready.

The ZIP contains source files and a generic image. You supply the compiled addon and its distribution. Copying the source ZIP into the server’s plugins folder will not make the menus visible.

| Setting | Accepted values |
| --- | --- |
| `VoteSettings.EndMapVoteMenuMode` (including RTV) | `wasd`, `chat`, `both`, `panorama` |
| `VoteSettings.NominationsMenuMode` | `wasd`, `chat`, `both`, `panorama` |
| `PoolVoteSettings.MenuMode` | `wasd`, `chat`, `both`, `panorama` |
| `MenuSettings.MapChooserAdminMenu` | `wasd`, `panorama` |
| `MenuSettings.PanoramaControlMode` | `wasd`, `mouse`, `both` |

For a **menu**, `both` opens WASD and chat. For **Panorama controls**, `both` enables keyboard and mouse. If a player is using another interactive menu managed by GG1MapChooser, the map ballot waits for it to close. Everyone shares the original deadline.

### Custom map pictures

From the plugin **source repository**, put images such as `de_mirage.png` in one folder. Include your own `default.png` for missing images. Run this command with Python 3.10+ and Make, replacing both paths.

```sh
make pack_panorama MAP_LIST="/path/to/GGMCmaps.json" PREVIEWS="/path/to/pictures"
```

Compile the resulting `dist/ggmc-panorama.zip` as above and install its paired `dist/GG1MapPreviews.json` in `csgo/cfg/`. Local 320 × 180 PNG files work without Pillow. JPEGs, resizing and Workshop downloads require Pillow. For missing local images the script can send the map IDs to Steam. Provide every picture locally to avoid those requests.

## Commands

### Players

| Where | Command | Action |
| --- | --- | --- |
| Chat | `!mapinfo`, `/mapinfo` | Show the current [Workshop ID, code and title](docs/configuration.md#current-map-details) privately. |
| Client console | `css_mapinfo` | Show the same details in your chat. |
| Chat | `rtv`, `!rtv`, `/rtv` | Request an early map vote. |
| Chat | `rtm`, `!rtm`, `/rtm` | Request a pool vote if enabled. The client console also accepts `css_rtm`. |
| Chat | `nominate` or `yd` | Open the nomination menu. |
| Chat | `nominate de_mirage` | Nominate a specific map before the vote. |
| Chat | `nextmap` | Show the selected next map. |
| Client console | `revote` | Reopen the current map ballot before it closes. Select again to replace your vote. |
| Client console | `timeleft` | Check the active time or round limit. |

### Administrators

Player administrators need [the CounterStrikeSharp permission](https://docs.cssharp.dev/docs/admin-framework/defining-admins.html) `@css/changemap`. Use `!maps` in chat or `css_maps` in the client console for the admin menu. It can change or queue a map, start a vote, ask a yes/no question and manage pools.

| Console command | Action |
| --- | --- |
| `setnextmap de_mirage` | Queue an exact map key from the active list. |
| `ggmap de_mirage` | Start a map change. A unique partial match also works. |
| `reloadmaps` | Read the map list again and clear the preview cache. |
| `mapweights` | Inspect weights in the active regular pool. This diagnostic also works for players. |

### Server console and other plugins

| Command | Action |
| --- | --- |
| `ggmc_mapvote_start 30` | Choose the next map. With `ChangeMapAfterVote: false`, set `nextlevel` and leave the current map running. |
| `ggmc_mapvote_with_change 30` | Vote, then start the change to the winner. |
| `ggmc_change_nextmap` | Change to the queued map. **If none is queued, this picks a random eligible map.** |
| `ggmc_auto_mapchange` | Start a change to a random eligible map. |
| `ggmc_nortv` | Block RTV for now. This leaves the configuration unchanged. |

Both vote commands accept an optional duration from 1 to 58 seconds. If omitted or outside that range, the plugin uses `VoteSettings.VotingTime`. Immediate changes have a five-second countdown.

## Troubleshooting

| Symptom | Check first |
| --- | --- |
| `meta list` is unknown | Check Metamod and the server’s `gameinfo.gi` using the installation guide above. |
| Plugin fails to load | Check the server log for a missing assembly. Verify the .NET runtime, the shared API and the directory names. Avoid `csgo/csgo/`. |
| `GGMCmaps.json not found!` or `Could not load mapcycle!` | Check the exact path, filename, JSON syntax and at least one non-empty pool. Restart after fixing a failed start-up. |
| No automatic vote | The starter profile is manual. Check the selected profile and the live value of `mp_timelimit` or `mp_maxrounds`. |
| Too few maps | Check player limits, zero weights, the low-player list and `RememberPlayedMaps`. Reduce the history for a short list. |
| No admin menu | Check `@css/changemap`, close other menus and wait for any current vote to finish. |
| Panorama is invisible | Switch the affected menu back to `wasd` and restart. Verify that the compiled addon is mounted on both server and client. |
| All pictures look the same | The starter pack uses one placeholder. For unique pictures, check the map keys and deploy the JSON from the same build as the addon. |
| Two votes appear | Check for `both` mode, another map chooser or two plugins scheduling a vote. |

## For developers

Use the .NET 10 SDK. Place the [ggmcAPI repository](https://github.com/ssypchenko/ggmcAPI) beside `GG1MapChooser/` so `../ggmcAPI/ggmcAPI.csproj` resolves. Use the API containing `IPanoramaMenuManager` (revision `75b2f2f` for this release). From the plugin directory run `dotnet build GG1MapChooser.csproj -c Release`. The plugin output is in `bin/Release/net10.0/`. The API build is in `../ggmcAPI/bin/Release/net10.0/`.

| Capability | Interface | Purpose |
| --- | --- | --- |
| `ggmc:api` | `MCIAPI` | Check vote and menu state, update weights and listen for `CanVoteEvent`. |
| `ggmc:wasdmanager` | `IWasdMenuManager` | Create and manage WASD menus or request a Panorama adapter with `MenuByType`. |
| `ggmc:panorama` | `IPanoramaMenuManager` | Open menus, inspect input state and manage custom HUD panels. See the [API guide and C# example](docs/panorama-api.md). |

<details>
<summary>Preview layouts locally with Node.js</summary>

In the source repository, run `make preview_panorama` or `node tools/panorama-viewer/server.mjs`. Open [the local viewer](http://127.0.0.1:4173). Use `make preview_panorama PREVIEW_PORT=4174` to change the port. The viewer has no package dependencies.

Pair `admin_template.xml` with `!maps` and `map_votes_template.xml` with nominations or RTV. **Controls** imports the plugin and map JSON files, selects pools and adjusts input, thumbnails and voting. The RTV simulation starts after the request threshold. Exported settings retain untouched imported fields.

Edit XML or CSS to preview changes. Switching templates keeps drafts until you refresh the page. **Refresh** restores the current template. Download the edited source before leaving. To preview a GunGame layout, choose **Open XML and CSS**, select `gungame.xml` and `gungame.css`, then choose **Load files**. Use **Contents**, **Only**, **Show all** and **Preview values** to isolate elements and try sample data. Visibility and sample values affect the preview only.

The browser approximates the game on a 1280 × 720 canvas and substitutes some fonts and images. Check the compiled layout, proportions and HUD interaction in CS2. Run `node tools/panorama-viewer/server.mjs --build` to generate a static copy in `dist/panorama-viewer/`.

</details>

## Credits and licence

Thanks to [UMC Mapchooser](https://forums.alliedmods.net/showthread.php?t=134190) for the original ideas, [T3Marius](https://github.com/T3Marius/T3Menu-API) for the WASD menu design, crashzk for the Portuguese translation and YuYueCraft for the Chinese translation.

[MIT licence](LICENSE) · [Release notes](RELEASE_NOTES.md) · [Support development via PayPal](https://www.paypal.com/cgi-bin/webscr?cmd=_s-xclick&hosted_button_id=APGJ8MXWRDX94)
