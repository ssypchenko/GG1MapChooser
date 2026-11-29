# GG1MapChooser Panorama API

GG1MapChooser exposes `IPanoramaMenuManager.Capability` (`ggmc:panorama`)
from the existing `ggmcAPI` assembly. Use one shared copy of `ggmcAPI.dll`
with GG1MapChooser. The existing WASD capability remains available.

Menu and panel operations run on the game thread. Acquire one owner per
calling plugin and dispose it on unload. Disposing the owner closes its
active menus and panels and cancels their timers. Top-level open operations
return `Busy` if an interactive UI managed by GG1MapChooser is already open.
Passive panels can stay open while a menu is in use.

## Configuration

The menu mode selects the renderer directly. Existing installations can
keep their configuration. Next-map voting, nominations and the admin menu
default to `wasd`. The sample below shows the settings for a first update
with those menus still using WASD.

```json
{
  "MenuSettings": {
    "MapChooserAdminMenu": "wasd",
    "PanoramaControlMode": "wasd",
    "ShowMapThumbnails": false
  },
  "VoteSettings": {
    "NominationsMenuMode": "wasd",
    "EndMapVoteMenuMode": "wasd",
    "YesNoCS2NativeVote": true,
    "EndMapVoteKeepPanorama": false
  }
}
```

Set `EndMapVoteMenuMode`, `NominationsMenuMode`, `MapChooserAdminMenu`,
or `PoolVoteSettings.MenuMode` to `panorama` to enable it for that scenario.
RTV uses the next-map vote setting. A disabled pool vote remains disabled.
This example enables Panorama for voting, nominations and administration:

```json
{
  "VoteSettings": {
    "NominationsMenuMode": "panorama",
    "EndMapVoteMenuMode": "panorama",
    "YesNoCS2NativeVote": true,
    "EndMapVoteKeepPanorama": true
  },
  "MenuSettings": {
    "MapChooserAdminMenu": "panorama",
    "PanoramaControlMode": "wasd",
    "ShowMapThumbnails": true
  }
}
```

The `PanoramaControlMode` setting applies to GG1MapChooser Panorama menus.
Third-party owners choose `Wasd`, `Mouse` or `Both` when constructing the
root menu. A submenu uses the root menu's input mode. Keyboard controls
use the existing `ScrollUp`, `ScrollDown`, `Choose`, `Back` and `Exit` settings.
Keyboard hints appear for `Wasd` and `Both`.

`VoteSettings.YesNoCS2NativeVote` selects the native CS2
yes/no vote with `true` and chat with `false`. If it is absent, the previous
`YesNoVotePanorama` value is used. This setting does not choose the interface
for next-map votes.

Keep `EndMapVoteKeepPanorama` at `false` to close a Panorama map vote after
the player votes. Set it to `true` to keep the menu visible until the player
closes it or three seconds after the vote ends. Set `ShowMapThumbnails` to
`true` to show map previews or the default image where no preview is found.

## Standard menu templates

| Element ID | Contract |
| --- | --- |
| `ggmc-menu` | Root starts hidden. The server applies `shown` and, when applicable, `mouse`. |
| `ggmc-title`, `ggmc-timer`, `ggmc-controls` | Labels bind `{s:value}`. Timer and controls use `shown` for visibility. |
| `ggmc-row-0` through `ggmc-row-5` | Six Button elements. The server sets `shown`, `selected` and `disabled`. |
| `ggmc-row-N-name`, `ggmc-row-N-count` | Labels bind `{s:value}`. Count uses `shown` when supplied. |
| `ggmc-row-N-preview` | Map template image panel. `shown` and the generated `preview-*` class select the image. |
| `ggmc-prev`, `ggmc-next`, `ggmc-back`, `ggmc-close` | Navigation buttons use `shown` when available. The back and close labels bind `{s:value}` under IDs `ggmc-back-label` and `ggmc-close-label`. |

Use `admin_template` or `map_votes_template` as the template name. Each
built-in XML includes only its matching stylesheet, which contains the
complete styling for that menu. A custom menu XML under `panorama/layout/`
can supply its own styles while retaining the standard menu IDs it uses. Use stable application keys for selections.
For the map template, the prep script produces the optional CSS preview
classes from map texture URIs. Display text is localised by the calling
plugin per player. Refresh a definition after changing its dynamic data,
for example a count supplied by a delegate.

MapChooser applies `ggmc-map-vote` to its public map votes. The class places up
to five map cards at the top of the screen. The optional `ggmc-vote-skip` and
`ggmc-vote-extend` buttons share a separate column. Map lists for nominations
and administrative selection use the same row IDs in a vertical layout.

## Arbitrary panels

Supply the XML resource and a panel ID. The panel starts hidden in CSS and
uses `shown` to become visible. Use the panel ID as a prefix for its element
IDs, such as `example-status-text` for `example-status`. This scopes updates
to one panel when an XML file contains several. Bind the names passed as
`PanoramaPanelText.Variable` in the XML. For click handling, list the panel's
button IDs, set `CaptureInput`, and provide a callback. Supply `IsAvailable`
to apply an access check on show and click. Use `SetPanelClasses` to change
CSS classes owned by the panel. A panel may also
specify a duration. Supply no capture and no click callback for a passive
panel.

## Example consumer

The following sample assumes the host provides `example_status.xml`
with a panel `example-status` and a label `example-status-text` bound to
`{s:value}`. Register localisation keys `sample.title`, `sample.open`
and `sample.updated` in the calling plugin's language files.

```csharp
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Extensions;
using MapChooserAPI;

public sealed class PanoramaExample : BasePlugin
{
    public override string ModuleName => "Panorama Example";
    public override string ModuleVersion => "1.0.0";
    private IPanoramaOwner? owner;

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        owner = IPanoramaMenuManager.Capability.Get()?.AcquireOwner();
        AddCommand("css_panorama_example", "Open the Panorama example", (player, _) =>
        {
            if (player is not { IsValid: true } || owner is not { } activeOwner)
                return;

            var panel = new PanoramaPanelDefinition("example_status", "example-status")
            {
                Duration = TimeSpan.FromSeconds(5)
            };
            var menu = new PanoramaMenuDefinition("admin_template", PanoramaControlMode.Both,
                viewer => Translate(viewer, "sample.title"))
            {
                Items =
                [
                    new PanoramaMenuItem("status", viewer => Translate(viewer, "sample.open"))
                    {
                        Selected = (viewer, _) =>
                        {
                            var initial = new PanoramaPanelText("example-status-text", "value", "…");
                            if (activeOwner.ShowPanel(viewer, panel, [initial]) == PanoramaOpenResult.Opened)
                                activeOwner.UpdatePanel(viewer, panel,
                                    [initial with { Value = Translate(viewer, "sample.updated") }]);
                        }
                    }
                ]
            };
            activeOwner.OpenMenu(player, menu);
        });
    }

    private string Translate(CCSPlayerController player, string key)
    {
        using var culture = new WithTemporaryCulture(player.GetLanguage());
        return Localizer[key];
    }

    public override void Unload(bool hotReload) => owner?.Dispose();
}
```
