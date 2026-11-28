using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using MapChooserAPI;

namespace MapChooser;

public class WasdManager : IWasdMenuManager
{
    public WasdManager (MapChooser plugin)
    {
        _plugin = plugin;
    }
    private MapChooser _plugin;

    public void OpenMainMenu(CCSPlayerController? player, IWasdMenu? menu)
    {
        if (player != null && player.IsValid && menu != null)
        {
            if (_plugin.Panorama.Enabled && menu is PanoramaMenu { UseLegacyRenderer: false })
            {
                _plugin.Panorama.OpenBuiltIn(player, menu);
                return;
            }
            if (_plugin.Panorama.Enabled && _plugin.Panorama.Busy(player))
                return;
            if (WASDMenu.Players.TryGetValue(player.Slot, out var pl))
            {
                if (!pl.ActiveMenu)
                    pl.OpenMainMenu((WasdMenu)menu);
            }
        }
    }

    public void CloseMenu(CCSPlayerController? player)
    {
        if (player is { IsValid: true } && _plugin.Panorama.CloseBuiltIn(player))
            return;
        if (player != null && player.IsValid)
        {
            if (WASDMenu.Players.TryGetValue(player.Slot, out var pl))
            {
                pl.OpenMainMenu(null);
            }
        }
    }

    public void CloseSubMenu(CCSPlayerController? player)
    {
        if (player is { IsValid: true } && _plugin.Panorama.Back(player))
            return;
        if (player != null && player.IsValid)
        {
            if (WASDMenu.Players.TryGetValue(player.Slot, out var pl))
            {
                pl.CloseSubMenu();
            }
        }
    }

    public void CloseAllSubMenus(CCSPlayerController? player)
    {
        if (player != null && player.IsValid)
        {
            if (WASDMenu.Players.TryGetValue(player.Slot, out var pl))
            {
                pl.CloseAllSubMenus();
            }
        }
    }

    public void OpenSubMenu(CCSPlayerController? player, IWasdMenu? menu)
    {
        if (player != null && player.IsValid && menu != null)
        {
            if (_plugin.Panorama.IsOpen(player))
            {
                _plugin.Panorama.OpenBuiltInSubmenu(player, menu);
                return;
            }
            if (WASDMenu.Players.TryGetValue(player.Slot, out var pl))
            {
                pl.OpenSubMenu(menu);
            }
        }
    }
    public void CloseActiveMenu(IWasdMenu? menu)
    {
        if (menu != null)
        {
            _plugin.Panorama.CloseLegacy(menu);
            foreach (var player in WASDMenu.Players.Values)
            {
                if (player.MainMenu == menu)
                {
                    player.OpenMainMenu(null);
                }
            }
        }
    }
    public void CloseActiveMenu(CCSPlayerController? player)
    {
        CloseMenu(player);
    }
    public IWasdMenu CreateMenu(string title = "", bool freezePlayer = true, bool displayOptionsCount = false)
    {
        WasdMenu menu = new WasdMenu
        {
            Title = title,
            FreezePlayer = freezePlayer,
            DisplayOptionsCount = displayOptionsCount
        };
        return menu;
    }
    public IWasdMenu CreatePanoramaMenu(string title = "", bool freezePlayer = true,
        bool displayOptionsCount = false, bool showMapPreviews = false)
    {
        return new PanoramaMenu
        {
            Title = title,
            FreezePlayer = freezePlayer,
            DisplayOptionsCount = displayOptionsCount,
            ShowMapPreviews = showMapPreviews,
            Template = showMapPreviews ? PanoramaMenuManager.Maps : PanoramaMenuManager.Admin
        };
    }

    public BaseMenu MenuByType(string menuType, string title, BasePlugin plugin)
    {
        return new WasdMenuMM(title, _plugin, string.Equals(menuType, "panorama", StringComparison.OrdinalIgnoreCase));
    }

    public BaseMenu MenuByType(Type menuType, string title, BasePlugin plugin)
    {
        return new WasdMenuMM(title, _plugin, menuType == typeof(PanoramaMenu));
    }
}
