# GG1MapChooser v2.1.0 — Round-end RTV, extra rounds and Workshop details

## Changes since 2.0.0

- **Finish the round after RTV.** Set `RTVSettings.MapChangeAfterRoundEnd` to `true` to start the usual five-second changeover at the first round end after the result. The vote opens as soon as players reach the threshold. The default is `false`. If an extension wins, it takes effect immediately.
- **Extend a map by rounds.** Enable `VoteSettings.ExtendMapInVote` and set `ExtendMapTimeOrRounds` to `"rounds"`. A winning extension adds `ExtendMapTimeRounds` (default 12) to `mp_maxrounds`. The option is hidden when rounds are unlimited. The default `"time"` mode still uses `ExtendMapTimeMinutes`. Both modes respect `MaxExtendMapCount`.
- **Check the current Workshop map.** Type `!mapinfo` or `/mapinfo` in chat, or `css_mapinfo` in the client console. Only the caller sees the ID, code and title. The plugin reads local `publish_data.txt` files at map load and caches the result. It can also find maps loaded by name from a collection. Missing or ambiguous details appear as `unavailable`.
- **Fixed duplicate RTV and RTM messages.** CounterStrikeSharp handles prefixed commands such as `!rtv` and `/rtm` once. Plain `rtv` and `rtm` still work in chat.

## Downloads

| File | Use |
| --- | --- |
| **GG1MapChooser.2.1.0.zip** | Server plugin, shared ggmcAPI, Newtonsoft.Json 13.0.4, five language files, examples and documentation. |
| **GG1MapChooser.Panorama.2.1.0.zip** | Optional source files for your own Workshop addon. The layouts, styles and placeholder are unchanged from 2.0.0. |

Built for **.NET 10** against **CounterStrikeSharp.API 1.0.381**.

## Upgrading from 2.0.0

Stop the server, back up the plugin and settings, then replace the `plugins/GG1MapChooser/` directory from the server ZIP. Keep your existing configuration, map list and shared libraries. Your Panorama addon needs no rebuild. Restart and check that the plugin reports `v2.1.0`.

All new settings are optional. See **README.md** in the server ZIP for configuration examples, first installation and upgrades from 1.8.1.
