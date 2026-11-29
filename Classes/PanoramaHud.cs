using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;

namespace MapChooser;

internal sealed class PanoramaHud
{
    internal static CCSCustomHudLayout? Create(string resource)
    {
        var layout = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
        if (layout is not { IsValid: true })
            return null;

        layout.StrLayout = resource;
        layout.DispatchSpawn();
        return layout.IsValid ? layout : null;
    }

    private readonly Dictionary<(string, string), string> text = new();
    private readonly Dictionary<(string, string), bool> classes = new();

    internal void Text(CCSCustomHudLayout layout, CCSPlayerController player, string id, string variable, string value)
    {
        var key = (id, variable);
        if (text.TryGetValue(key, out var previous) && previous == value)
            return;

        layout.SetDialogVariableStringForPlayer(player, id, variable, value);
        text[key] = value;
    }

    internal void Class(CCSCustomHudLayout layout, CCSPlayerController player, string id, string name, bool enabled)
    {
        var key = (id, name);
        if (classes.TryGetValue(key, out var previous) && previous == enabled)
            return;

        layout.SetHasClassForPlayer(player, id, name, enabled);
        classes[key] = enabled;
    }

    internal void Clear(CCSCustomHudLayout layout, CCSPlayerController player)
    {
        foreach (var key in text.Keys)
            layout.SetDialogVariableStringForPlayer(player, key.Item1, key.Item2, "");
        foreach (var key in classes.Keys)
            layout.SetHasClassForPlayer(player, key.Item1, key.Item2, false);
        text.Clear();
        classes.Clear();
    }
}
