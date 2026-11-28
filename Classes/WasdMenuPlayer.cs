using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using Microsoft.Extensions.Localization;
using CounterStrikeSharp.API.Modules.Memory;
using MapChooserAPI;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace MapChooser;

public class WasdMenuPlayer
{
    private readonly MapChooser _plugin;
    public WasdMenuPlayer(MapChooser plugin)
    {
        _plugin = plugin;
        MoveType = _plugin.Config.MenuSettings.FreezeMode;
    }
    public CCSPlayerController player { get; set; } = null!;
    public WasdMenu? MainMenu = null;
    public LinkedListNode<IWasdMenuOption>? CurrentChoice = null;
    public LinkedListNode<IWasdMenuOption>? MenuStart = null;
    public string CenterHtml = "";
    public int VisibleOptions = 5;
    public IStringLocalizer? Localizer = null;
    public PlayerButtons Buttons { get; set; }
    string strSelect = "Select";
    string strMove = "Move";
    string strExit = "Exit";
    string strBack = "Back";
    string bottomMenuLine = "";
    string bottomSubMenuLine = "";
    private bool panoramaVisible;
    private string displayedHtml = "";
    private DateTime nextHtmlRefresh;
    private readonly int MoveType;
    public bool ActiveMenu
    {
        get
        {
            if (CurrentChoice == null || MainMenu == null)
                return false;
            else
                return true;
        }
    }
    public void UpdateLocalization()
    {
        if (player != null && Localizer != null)
        {
            using (new WithTemporaryCulture(player.GetLanguage()))
            {
                strSelect = Localizer["menu.select"];
                strMove = Localizer["menu.move"];
                strExit = Localizer["menu.exit"];
                strBack = Localizer["menu.back"];
            }
            bottomMenuLine = $"<font color='#ff3333' class='fontSize-sm'>{strMove}:<font color='#f5a142'>[{_plugin.Config.MenuSettings.ScrollUp}/{_plugin.Config.MenuSettings.ScrollDown}]<font color='#FFFFFF'>|<font color='#ff3333' class='fontSize-m'>{strSelect}:<font color='#f5a142'>[{_plugin.Config.MenuSettings.Choose}]<font color='#FFFFFF'>|<font color='#ff3333'>{strExit}:<font color='#f5a142'>[{_plugin.Config.MenuSettings.Exit}]</font><br>";
            bottomSubMenuLine = $"<font color='#ff3333' class='fontSize-sm'>{strSelect}:<font color='#f5a142'>[{_plugin.Config.MenuSettings.Choose}]<font color='#FFFFFF'>|<font color='#ff3333' class='fontSize-m'>{strBack}:<font color='#f5a142'>[{_plugin.Config.MenuSettings.Back}]<font color='#FFFFFF'>|<font color='#ff3333'>{strExit}:<font color='#f5a142'>[{_plugin.Config.MenuSettings.Exit}]</font><br>";
        }
    }
    public void OpenMainMenu(WasdMenu? menu)
    {
        HidePanorama();
        if (menu == null)
        {
            CurrentChoice = null;
            CenterHtml = "";
            PresentCenterHtml(DateTime.UtcNow);
            if (MainMenu != null && MainMenu.FreezePlayer && player != null)
            {
                player.UnFreeze();
            }
            MainMenu = null;
            if (player != null)
                _plugin.wASDMenu.ClearButtons(player.Slot);
            _plugin.KeyboardMenusChanged();
            return;
        }
        MainMenu = menu;
        VisibleOptions = GetVisibleOptions(menu);
        CurrentChoice = MainMenu.Options?.First;
        MenuStart = CurrentChoice;
        
        if (MainMenu.FreezePlayer && player != null)
        {
//            _plugin.Logger.LogInformation("*************player freezed");
            player.Freeze(MoveType);
        }

        if (_plugin.Config.MenuSettings.SoundInMenu && player != null)
        {
            player.ExecuteClientCommand("play Ui/buttonrollover.vsnd_c");
        }
        UpdateCenterHtml();
        _plugin.KeyboardMenusChanged();
    }

    internal void PresentCenterHtml(DateTime now)
    {
        if (player is not { IsValid: true } controller)
            return;
        if (CenterHtml == displayedHtml && (CenterHtml.Length == 0 || now < nextHtmlRefresh))
            return;

        controller.PrintToCenterHtml(CenterHtml.Length == 0 ? " " : CenterHtml, 2);
        displayedHtml = CenterHtml;
        nextHtmlRefresh = now.AddSeconds(1);
    }

    public void OpenSubMenu(IWasdMenu? menu)
    {
        if (menu == null)
        {
            if (panoramaVisible || MainMenu is PanoramaMenu)
                VisibleOptions = GetVisibleOptions(MainMenu);
            CurrentChoice = MainMenu?.Options?.First;
            MenuStart = CurrentChoice;
            if (_plugin.Config.MenuSettings.SoundInMenu && player != null)
            {
                player.ExecuteClientCommand("play Ui/buttonrollover.vsnd_c");
            }
            UpdateCenterHtml();
            return;
        }

        VisibleOptions = GetVisibleOptions(menu);
        CurrentChoice = menu.Options?.First;
        MenuStart = CurrentChoice;
        if (_plugin.Config.MenuSettings.SoundInMenu && player != null)
        {
            player.ExecuteClientCommand("play Ui/buttonrollover.vsnd_c");
        }
        UpdateCenterHtml();
    }
    public void GoBackToPrev(LinkedListNode<IWasdMenuOption>? menu)
    {
        if (menu == null)
        {
            if (panoramaVisible || MainMenu is PanoramaMenu)
                VisibleOptions = GetVisibleOptions(MainMenu);
            CurrentChoice = MainMenu?.Options?.First;
            MenuStart = CurrentChoice;
            UpdateCenterHtml();
            return;
        }

        VisibleOptions = GetVisibleOptions(menu.Value.Parent);
        CurrentChoice = menu;
        int pageSize = menu.Value.Parent is PanoramaMenu ? VisibleOptions : 5;
        if (CurrentChoice.Value.Index >= pageSize)
        {
            MenuStart = CurrentChoice;
            for (int i = 1; i < pageSize; i++)
            {
                MenuStart = MenuStart?.Previous;
            }
        }
        else
            MenuStart = CurrentChoice.List?.First;
        if (_plugin.Config.MenuSettings.SoundInMenu && player != null)
        {
            player.ExecuteClientCommand("play Ui/buttonrollover.vsnd_c");
        }
        UpdateCenterHtml();
    }

    public void CloseSubMenu()
    {
        if(CurrentChoice?.Value.Parent?.Prev == null)
        {
            if (MainMenu != null && MainMenu.FreezePlayer && player != null)
            {
                player.UnFreeze();
            }
            return;
        }
        GoBackToPrev(CurrentChoice?.Value.Parent.Prev);
    }

    public void CloseAllSubMenus()
    {
        OpenSubMenu(null);
    }

/*    public void CloseMenu()
    {
        if (MainMenu == null)
            return;

        CurrentChoice = null;
        MenuStart = null;
        CenterHtml = "";

        if (player != null)
        {
            if (MainMenu != null && MainMenu.FreezePlayer)
            {
                player.UnFreeze();
            }
            player.PrintToCenterHtml(" ");
        }
        MainMenu = null;
    } */
    
    public void Choose()
    {
        if (player != null)
        {
            if (CurrentChoice?.Value?.DisableOption == DisableOption.None)
            {
                if (_plugin.Config.MenuSettings.SoundInMenu)
                {
                    player.ExecuteClientCommand("play Ui/buttonrollover.vsnd_c");
                }
                CurrentChoice?.Value.OnChoose?.Invoke(player, CurrentChoice.Value);
                switch (CurrentChoice?.Value.PostSelectAction)
                {
                    case PostSelectAction.Close:
                        if (MainMenu != null && MainMenu.FreezePlayer)
                        {
                            player.UnFreeze();
                        }
                        CloseAllSubMenus();
                        break;
                    case PostSelectAction.Reset:
                        OpenMainMenu(MainMenu);
                        break;
                    case PostSelectAction.Nothing:
                    default:
                        break;
                }
            }
            else
            {
                if (_plugin.Config.MenuSettings.SoundInMenu)
                {
                    player.ExecuteClientCommand("play Ui/menu_negative.vsnd_c");
                }
            }
        }
    }

    public void ScrollDown()
    {
        if(CurrentChoice == null || MainMenu == null)
            return;
        CurrentChoice = CurrentChoice.Next ?? CurrentChoice.List?.First;
        MenuStart = CurrentChoice!.Value.Index >= VisibleOptions ? MenuStart!.Next : CurrentChoice.List?.First;
        if (_plugin.Config.MenuSettings.SoundInMenu && player != null)
        {
            player.ExecuteClientCommand("play Ui/buttonclick.vsnd_c");
        }
        UpdateCenterHtml();
    }
    
    public void ScrollUp()
    {
        if(CurrentChoice == null || MainMenu == null)
            return;
        CurrentChoice = CurrentChoice.Previous ?? CurrentChoice.List?.Last;
        if (CurrentChoice == CurrentChoice?.List?.Last && CurrentChoice?.Value.Index >= VisibleOptions)
        {
            MenuStart = CurrentChoice;
            for (int i = 0; i < VisibleOptions-1; i++)
                MenuStart = MenuStart?.Previous;
        }
        else
            MenuStart = CurrentChoice!.Value.Index >= VisibleOptions ? MenuStart!.Previous : CurrentChoice.List?.First;
        if (_plugin.Config.MenuSettings.SoundInMenu && player != null)
        {
            player.ExecuteClientCommand("play Ui/buttonclick.vsnd_c");
        }
        UpdateCenterHtml();
    }

    internal void RefreshOptions()
    {
        if (panoramaVisible && CurrentChoice?.Value.Parent is PanoramaMenu menu)
        {
            if (menu.DisplayOptionsCount)
                _plugin.MapVoteHud.RefreshCounts(this);
            return;
        }

        UpdateCenterHtml();
    }

    private static int GetVisibleOptions(IWasdMenu? menu) =>
        menu is PanoramaMenu ? MapVoteHud.Rows : menu?.Title != "" ? 4 : 5;

    private void HidePanorama()
    {
        if (panoramaVisible)
        {
            _plugin.MapVoteHud.Hide(this);
            panoramaVisible = false;
        }
    }

    public void UpdateCenterHtml()
    {
        if (CurrentChoice == null || MainMenu == null)
        {
            HidePanorama();
            return;
        }

        if (CurrentChoice.Value.Parent is PanoramaMenu panorama)
        {
            var keys = _plugin.Config.MenuSettings;
            string controls = panorama.Prev == null
                ? $"[{keys.ScrollUp}/{keys.ScrollDown}] {strMove}   [{keys.Choose}] {strSelect}   [{keys.Exit}] {strExit}"
                : $"[{keys.Choose}] {strSelect}   [{keys.Back}] {strBack}   [{keys.Exit}] {strExit}";
            if (_plugin.MapVoteHud.Draw(this, _plugin, panorama, controls))
            {
                CenterHtml = "";
                panoramaVisible = true;
                return;
            }
        }

        HidePanorama();
        StringBuilder builder = new StringBuilder();
        builder.AppendLine("<div>");
        int i = 0;
        LinkedListNode<IWasdMenuOption>? option = MenuStart;        
        if (option != null && option.Value != null && option.Value.Parent != null)
        {
            if (option.Value.Parent.Title != "")
            {
                builder.Append($"<b><font color='red' class='fontSize-m'>{option.Value.Parent.Title}</font></b><br>");
            }
            string leftArrow = "◄";
            string rightArrow = "►";
            string votesText = "";
            //            int votesCount;
            while (i < VisibleOptions)
            {
                if (MainMenu.DisplayOptionsCount)
                {
                    if (option?.Value.Count > 0)
                    {
                        votesText = $"<font color='green'>({option?.Value.Count})</font>";
                    }
                    else
                    {
                        votesText = "";
                    }
                }
                if (option == CurrentChoice)
                {
                    string colour = option?.Value?.DisableOption == DisableOption.None ? "#9acd32" : "#808080";
                    builder.AppendLine($"<font color='yellow'>{rightArrow}[</font> <font color='{colour}' class='fontSize-m'>{option?.Value?.OptionDisplay}</font>{votesText} <font color='yellow'>]{leftArrow}</font></b><br>");
                }
                else
                {
                    string colour = option?.Value?.DisableOption == DisableOption.None ? "white" : "#808080";
                    builder.AppendLine($"<font color='{colour}' class='fontSize-m'>{option?.Value?.OptionDisplay}</font>{votesText}<br>");
                }
                i++;
                option = option?.Next;
                if (option == null)
                {
                    break; // Exit the loop if there are no more options
                }
            }
        }

        if (option != null) { // more options
            builder.AppendLine("<img src='https://raw.githubusercontent.com/ssypchenko/GG1MapChooser/main/Resources/arrow.gif' class=''> <img src='https://raw.githubusercontent.com/ssypchenko/GG1MapChooser/main/Resources/arrow.gif' class=''> <img src='https://raw.githubusercontent.com/ssypchenko/GG1MapChooser/main/Resources/arrow.gif' class=''><br>");
        }

        if (MenuStart?.Value.Parent!.Prev != null)
        {
//            builder.AppendLine($"<font color='#ff3333' class='fontSize-sm'>{strSelect}:<font color='#f5a142'>[E]<font color='#FFFFFF'>|<font color='#ff3333' class='fontSize-m'>{strBack}:<font color='#f5a142'>[A]<font color='#FFFFFF'>|<font color='#ff3333'>{strExit}:<font color='#f5a142'>[R]</font><br>");
            builder.AppendLine(bottomSubMenuLine);
        }
        else
        {
//            builder.AppendLine($"<font color='#ff3333' class='fontSize-sm'>{strMove}:<font color='#f5a142'>[W/S]<font color='#FFFFFF'>|<font color='#ff3333' class='fontSize-m'>{strSelect}:<font color='#f5a142'>[E]<font color='#FFFFFF'>|<font color='#ff3333'>{strExit}:<font color='#f5a142'>[R]</font><br>");
            builder.AppendLine(bottomMenuLine);
        }
        builder.AppendLine("</div>");

        CenterHtml = builder.ToString();
    }
}
public static class CCSPlayerControllerExtensions
{
    public static void Freeze(this CCSPlayerController player, int MoveT = 1)
    {
        CCSPlayerPawn? playerPawn = player.PlayerPawn.Value;

        if (playerPawn == null)
        {
            return;
        }
        switch (MoveT)
        {
            case 1: // Obsolete
                playerPawn.ChangeMovetype(MoveType_t.MOVETYPE_OBSOLETE);
                break;
            case 2: // None
                playerPawn.ChangeMovetype(MoveType_t.MOVETYPE_NONE);
                break;
            case 3: // Invalid
                playerPawn.ChangeMovetype(MoveType_t.MOVETYPE_INVALID);
                break;
            default:
                break;
        }
    }
    public static void UnFreeze(this CCSPlayerController player)
    {
        CCSPlayerPawn? playerPawn = player.PlayerPawn.Value;

        if (playerPawn == null)
        {
            return;
        }
        playerPawn.ChangeMovetype(MoveType_t.MOVETYPE_WALK);
    }
    internal static void ChangeMovetype(this CBasePlayerPawn pawn, MoveType_t movetype)
    {
        pawn.MoveType = movetype;
        Schema.SetSchemaValue(pawn.Handle, "CBaseEntity", "m_nActualMoveType", movetype);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }
}
