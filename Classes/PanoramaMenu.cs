using CounterStrikeSharp.API.Core;
using MapChooserAPI;

namespace MapChooser;

public sealed class PanoramaMenu : WasdMenu
{
    public bool ShowMapPreviews { get; init; }
    internal bool UseLegacyRenderer { get; set; }
    internal string Template { get; init; } = PanoramaMenuManager.Maps;
    internal Func<CCSPlayerController, string>? TitleText { get; set; }
    internal Func<CCSPlayerController, IWasdMenuOption, string>? ItemText { get; set; }
    internal Func<CCSPlayerController, bool>? CanSelect { get; set; }
    internal Func<int?>? SecondsRemaining { get; set; }
}
