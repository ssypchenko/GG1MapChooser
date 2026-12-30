# GG1MapChooser settings

[Return to installation and commands](../README.md) · [Compiled defaults](../examples/GG1MapChooser.defaults.json) · [Starter profile](../examples/GG1MapChooser.json)

Edit `csgo/addons/counterstrikesharp/configs/plugins/GG1MapChooser/GG1MapChooser.json` and restart the server. Each heading below is a JSON section. Keep the outer `ConfigVersion` at `1`. **Defaults** are the values in the compiled plugin. The starter profile sets `RandomMapOnStart`, `LastDisconnectedChangeMap` and `WorkshopMapProblemCheck` to `false`.

For nomination, map vote and pool vote menus, choose `wasd`, `chat`, `both` (WASD and chat) or `panorama`. The alias `chatmenu` also selects chat. Blank or unrecognised values select WASD. Set up your addon before enabling Panorama.

## VoteSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `RememberPlayedMaps` | `3` | Keep this many recently played maps out of the random shortlist. Use 0 for no history. |
| `RememberNominatedMaps` | `0` | Keep recent nominations on cooldown after a vote. Zero disables this list. |
| `MapsInVote` | `5` | Number of map choices. Panorama, chat and combined ballots allow up to five. Allow for history and player limits when sizing a pool. |
| `VotesToWin` | `0.6` | Fraction needed for RTV. The native yes/no vote needs more than this fraction of eligible players to vote yes. The next-map ballot uses the highest count. |
| `AllowNominate` | `true` | Let each player propose one map at a time before the vote. |
| `NominationsMenuMode` | `"wasd"` | Choose the nomination menu. |
| `EndMapVoteMenuMode` | `"wasd"` | Choose the ballot for next-map votes, including RTV. |
| `YesNoCS2NativeVote` | `true` | Use the native CS2 yes/no vote for the admin question. False uses chat. The legacy key `YesNoVotePanorama` applies only if this key is absent. |
| `EndMapVoteKeepPanorama` | `false` | Keep the Panorama ballot visible after selection. It closes manually or three seconds after voting ends. Use `revote` to change the selection before the deadline. |
| `PanoramaSFUIString` | `"#SFUI_Vote_None"` | Legacy field. The native vote currently uses the fixed CS2 label `#SFUI_vote_changelevel`. Leave this field unchanged. |
| `VotingTime` | `25` | Seconds to cast a vote. |
| `ExtendMapInVote` | `false` | Offer an extension in the selected mode. |
| `ExtendMapTimeOrRounds` | `"time"` | Use `"time"` to extend a positive `mp_timelimit` or `"rounds"` to extend `mp_maxrounds`. Each mode leaves the other limit unchanged. |
| `ExtendMapTimeRounds` | `12` | Rounds added to the current limit. The rounds option is hidden if the limit or increment is zero or negative. |
| `ExtendMapTimeMinutes` | `10` | Minutes added in time mode. |
| `MaxExtendMapCount` | `0` | Maximum extensions on one map. Zero allows unlimited extensions. |
| `ChangeMapAfterVote` | `false` | Change after a normally deferred vote, using the configured delay. Leave false for round-based voting and when another plugin handles the change. |
| `SpectatorsCanVote` | `true` | Allow spectators to take part in map ballots. |
| `IncludeNoVote` | `false` | Add a way to abstain. Abstentions cannot win. |

## RTVSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `AllowRTV` | `true` | Allow players to request an early map change. |
| `MapChangeAfterRoundEnd` | `false` | Start the five-second changeover at the first round end after the RTV result. Voting still starts at the threshold. This overrides `ChangeMapAfterVote` for RTV only. An extension takes effect immediately. |
| `RTVDelayFromStart` | `90` | Seconds before requests open after match start. Use 0 for immediate requests. |
| `IntervalBetweenRTV` | `120` | Cooldown in seconds after an RTV starts. |
| `NoRTVafterRoundsPlayed` | `0` | Block requests once the number of completed rounds exceeds this value. Zero disables the restriction. |

## WinDrawSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `VoteDependsOnRoundWins` | `false` | Schedule the vote by rounds or wins. Set `mp_maxrounds` to at least 2. |
| `TriggerRoundsBeforeEnd` | `1` | Start when this many rounds remain, or this many wins remain if a team can clinch the match. |
| `TriggerRoundsBeforeEndVoteAtRoundStart` | `true` | Start at the beginning of the trigger round. False waits until the end of that round. |
| `TriggerVoteAtRoundStartSecondsFromStart` | `0` | Delay the round-start vote by this many seconds. |
| `ChangeMapAfterWinDraw` | `false` | Handle the map change after the match result. Keep `ChangeMapAfterVote` false. |

## TimeLimitSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `VoteDependsOnTimeLimit` | `false` | Schedule a vote using `mp_timelimit` in minutes. Set the limit before the first round. |
| `TriggerSecondsBeforeEnd` | `35` | Seconds before the limit to start the vote. Allow at least `VotingTime + 6` seconds and keep this below the full map duration. |
| `ChangeMapAfterTimeLimit` | `false` | Let the plugin schedule the change around the time limit. |
| `VoteNextRoundStartAfterTrigger` | `false` | Wait for the next round start after the timer fires. |
| `VoteRoundEndAfterTrigger` | `false` | Wait for the round end instead. Choose at most one of the two waiting options. |
| `MinutesExtendTimeLimitToRoundEnd` | `3` | Extra minutes allowed for a deferred vote. |

## PoolVoteSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `Enable` | `false` | Allow pool voting. Requires two or more pools and exactly one automatic vote trigger. |
| `DefaultPool` | `""` | Preferred pool on first load. If absent or unknown, use the first non-empty pool. A reload keeps the current pool if available. |
| `DelayFromStart` | `90` | Seconds before players can request a pool vote. |
| `IntervalBetweenVotes` | `120` | Seconds between pool vote starts. |
| `VotesToWin` | `0` | Fraction of requests needed to open the pool ballot. Zero uses `VoteSettings.VotesToWin`. |
| `VotingTime` | `20` | Seconds to cast a vote. |
| `BlockBeforeMapVoteSeconds` | `30` | Block pool votes close to a scheduled timed vote. Zero disables this guard. |
| `BlockBeforeMapVoteRounds` | `1` | Protect the final rounds before a scheduled round vote. Zero disables this guard. |
| `MenuMode` | `""` | Pool ballot interface. An empty value selects WASD. |

A flat map list forms one pool called `default`. For named pools, follow the [two-pool example](../examples/GGMCmaps.pools.json). A single leading pool wins. A tie, no votes or a win for the active pool leaves the pool unchanged. A scheduled map vote waits for a pool ballot to finish.

## DiscordSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `DiscordWebhook` | `""` | Private webhook URL. Leave empty to disable reporting. Never share a populated file. |
| `DiscordMessageMapStart` | `true` | Report loaded maps when a webhook is set. |
| `DiscordMessageAfterVote` | `false` | Report the winning map when a webhook is set. |
| `PictureExtension` | `"jpg"` | File extension for map images, without the leading dot. |

The optional [NextMapMessage.json](../examples/NextMapMessage.json) belongs beside the main settings. The plugin creates it if missing. Keep the first image object and set its URL to your image folder with a trailing slash. For Mirage, the plugin appends `de_mirage.jpg` by default. The displayed map name follows the text in `content`. These web images are separate from Panorama textures.

## MenuSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `MapChooserAdminMenu` | `"wasd"` | Use `wasd` or `panorama` for the admin menu. |
| `PanoramaControlMode` | `"wasd"` | Use `wasd`, `mouse` or `both` for the plugin’s Panorama menus. |
| `DisplayVotesCount` | `true` | Show live counts on WASD and Panorama map ballots. |
| `ShowMapThumbnails` | `false` | Show pictures in Panorama map lists. Missing pictures use the addon’s default texture. |
| `SoundInMenu` | `true` | Enable WASD navigation sounds. |
| `FreezePlayerInMenu` | `false` | Restrict movement in player menus that support freezing. |
| `FreezeAdminInMenu` | `true` | Restrict movement while using the admin menu. |
| `FreezeMode` | `1` | Movement method used for freezing. Keep the default unless testing a compatibility issue. |
| `ScrollUp` | `"W"` | Move to the previous option. |
| `ScrollDown` | `"S"` | Move to the next option. |
| `Choose` | `"E"` | Select the highlighted option. |
| `Back` | `"A"` | Return to the parent menu. |
| `Exit` | `"R"` | Close the menu. |

## OtherSettings

| Setting | Default | What it does |
| --- | --- | --- |
| `PrintPlayersChoiceInChat` | `true` | Announce choices to everyone. False sends feedback only to the voter. |
| `PrintNextMapForAll` | `false` | Show the answer to a next-map request to all players. |
| `DelayBeforeChangeSeconds` | `20` | Delay in seconds for configured post-vote or match-end changes. Immediate changes use their own five-second countdown. |
| `VoteStartSound` | `See defaults file` | Client sound path played at the start of a vote. Use an empty string for silence. |
| `RandomMapOnStart` | `true` | Request a random map on server start-up when the server remains empty. |
| `RandomMapOnStartDelay` | `40` | Seconds before the initial empty-server check. |
| `LastDisconnectedChangeMap` | `true` | Request a random change 60 seconds after the last player leaves if the server stays empty. |
| `WorkshopMapProblemCheck` | `true` | Legacy mismatch recovery. The recovery branch can request random changes and a server restart after repeated mismatches. The supplied starter and scenario profiles leave it off. |
| `TvStopRecord` | `false` | Issue `tv_stoprecord` before the five-second change countdown. |
| `DefaultMapWeight` | `1` | Positive weight for maps with `weight` set to -1. |
| `LowPlayerMaxPlayers` | `8` | Use the smaller list at or below this number of real players, including spectators. Zero disables it. |
| `LowPlayerMaps` | `{}` | Separate map dictionary for quiet periods. An empty object disables it. |

## Example for a quiet server

Copy the two fields below into the existing `OtherSettings` section. Use more maps for a longer history. For this three-map example, set `VoteSettings.RememberPlayedMaps` to `1` and `VoteSettings.MapsInVote` to `2`.

```json
{
  "LowPlayerMaxPlayers": 4,
  "LowPlayerMaps": {
    "de_mirage": { "ws": false, "display": "Mirage", "weight": 1 },
    "de_dust2": { "ws": false, "display": "Dust II", "weight": 1 },
    "cs_office": { "ws": false, "display": "Office", "weight": 1 }
  }
}
```

At four real players or fewer, map votes, RTV and automatic random changes use this list. At five, the active regular pool applies again. The small list never appears as a choice in pool votes.

## Current map details

At map start, plugin hot reload or `reloadmaps`, GG1MapChooser reads local Workshop metadata in the background. It uses the server's `game/bin/<platform>/steamapps/workshop/content/730/<id>/publish_data.txt`, where `<platform>` is `linuxsteamrt64` on Linux or `win64` on Windows. The server account needs read access. No Steam request, API key or additional storage is required.

A unique numeric `mapid` for the Workshop map across the configured pools selects the directory directly. Otherwise the plugin matches the current map name against `source_folder` in installed addons. This also covers maps launched by name from a collection. Keep IDs accurate. If several addons share a code, set the correct ID explicitly.

`!mapinfo` reads the cached result for the caller only. It shows the directory ID, `source_folder` and `title`. Missing or ambiguous details appear as `unavailable`, with the server map name as the fallback code. If the scan is still running, try again shortly.
