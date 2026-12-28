# GG1MapChooser v2.0.0 — Panorama menus and map previews

Players can now vote on up to five map cards with a countdown, optional thumbnails and live vote totals. Panorama is optional. The server package works on its own with WASD and chat menus.

## What’s new since 1.8.1

- Choose Panorama separately for next-map votes (including RTV), nominations, pool votes and the admin menu. Use the keyboard, mouse or both.
- Keep the ballot visible after voting with `EndMapVoteKeepPanorama`. Players can use `revote` before the deadline. **No Vote** and **Extend Map** have their own buttons.
- If a player is using another interactive menu managed by GG1MapChooser, the map ballot waits for it to close. The original deadline still applies. Late selections and callbacks from previous ballots are ignored.
- Prepare map previews from local pictures or Workshop images. The plugin reads `GG1MapPreviews.json` beside `GGMCmaps.json` in `csgo/cfg/`. Missing pictures use the addon’s default image.
- Plugin authors can use the new `ggmc:panorama` capability for menus, submenus and HUD panels. The existing map and WASD capabilities remain available.
- The server ZIP now includes a starter configuration, timed and round-based examples, a two-pool map list and a full settings reference. All five language files include the native yes/no vote prompt.

## Downloads

| File | Use |
| --- | --- |
| **GG1MapChooser.2.0.0.zip** | Install this on the server. Includes GG1MapChooser, the matching shared ggmcAPI, Newtonsoft.Json 13.0.4, five languages, configuration examples and documentation. |
| **GG1MapChooser.Panorama.2.0.0.zip** | Optional source files for your own CS2 Workshop addon. Includes two layouts, their styles and a generic placeholder. You compile and distribute the addon yourself. |

Built for **.NET 10** against **CounterStrikeSharp.API 1.0.381**.

## Upgrading from 1.8.1

1. Stop the server and back up the plugin, shared libraries, configuration and map list.
2. Update the plugin, language files and shared `ggmcAPI` together. Keep one copy of `ggmcAPI.dll` in `csgo/addons/counterstrikesharp/shared/ggmcAPI/`. Check any shared Newtonsoft.Json installation before replacing it.
3. Keep your existing `GGMCmaps.json`, `GG1MapChooser.json` and `NextMapMessage.json`. Existing WASD and chat settings remain valid. The native yes/no option is now called `YesNoCS2NativeVote`. The old `YesNoVotePanorama` key still works when the new key is absent.
4. Restart and test a vote with `ggmc_mapvote_start 30` in the server console. Enable Panorama only after both the server and joining clients load your compiled addon.

For a first installation, follow **README.md** in the server ZIP. The starter profile leaves scheduled voting and automatic empty-server changes off. Choose a timed or round-based profile when you are ready.
