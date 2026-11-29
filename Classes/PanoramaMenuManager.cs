using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using MapChooserAPI;
using Microsoft.Extensions.Logging;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace MapChooser;

internal sealed class PanoramaMenuManager(MapChooser plugin) : IPanoramaMenuManager
{
    internal const string Maps = "map_votes_template";
    internal const string Admin = "admin_template";
    private const int Rows = 6;
    internal const int MapVoteLimit = 5;
    private const string Root = "ggmc-menu";

    private sealed class Owner(PanoramaMenuManager manager) : IPanoramaOwner
    {
        internal bool Disposed { get; private set; }

        public PanoramaOpenResult OpenMenu(CCSPlayerController player, PanoramaMenuDefinition menu) =>
            manager.Open(this, player, menu, null);
        public IReadOnlyList<PanoramaOpenResult> OpenMenu(IEnumerable<CCSPlayerController> players, PanoramaMenuDefinition menu) =>
            players.Select(player => OpenMenu(player, menu)).ToArray();
        public void RefreshMenu(PanoramaMenuDefinition menu) => manager.Refresh(menu, this);
        public void CloseMenu(CCSPlayerController player)
        {
            if (manager.Find(player) is { } menu && menu.Owner == this)
                manager.Close(menu);
        }
        public void CloseMenu(PanoramaMenuDefinition menu)
        {
            foreach (var view in manager.menus.Values.Where(view => view.Owner == this &&
                ReferenceEquals(view.RootPage.Menu, menu)).ToArray())
                manager.Close(view);
        }
        public PanoramaOpenResult ShowPanel(CCSPlayerController player, PanoramaPanelDefinition panel,
            IReadOnlyCollection<PanoramaPanelText> text) => manager.ShowPanel(this, player, panel, text);
        public IReadOnlyList<PanoramaOpenResult> ShowPanel(IEnumerable<CCSPlayerController> players,
            PanoramaPanelDefinition panel, IReadOnlyCollection<PanoramaPanelText> text) =>
            players.Select(player => ShowPanel(player, panel, text)).ToArray();
        public void UpdatePanel(CCSPlayerController player, PanoramaPanelDefinition panel,
            IReadOnlyCollection<PanoramaPanelText> text)
        {
            if (manager.FindPanel(this, player, panel) is { } view)
                PanoramaMenuManager.UpdatePanel(view, text);
        }
        public void SetPanelClasses(CCSPlayerController player, PanoramaPanelDefinition panel,
            IReadOnlyCollection<PanoramaPanelClass> classes)
        {
            if (manager.FindPanel(this, player, panel) is not { } view || !Matches(view.Layout, view.LayoutId))
                return;

            foreach (var element in classes)
                if (OwnsElement(panel.PanelId, element.ElementId) &&
                    (element.ElementId != panel.PanelId || element.ClassName != "shown"))
                    view.Hud.Class(view.Layout, player, element.ElementId, element.ClassName, element.Enabled);
        }

        public void HidePanel(CCSPlayerController player, PanoramaPanelDefinition panel)
        {
            if (manager.FindPanel(this, player, panel) is { } view)
                manager.Close(view);
        }
        public void HidePanel(IEnumerable<CCSPlayerController> players, PanoramaPanelDefinition panel)
        {
            foreach (var player in players)
                HidePanel(player, panel);
        }
        public void Dispose()
        {
            if (Disposed)
                return;

            Disposed = true;
            manager.CloseOwner(this);
        }
    }

    private sealed record Page(PanoramaMenuDefinition Menu, IWasdMenu? Legacy, int Position = 0, int Start = 0)
    {
        internal bool IsMapVote => Legacy is PanoramaMenu { IsMapVote: true };

        internal int ItemIndexForRow(int row)
        {
            int index = Start + row;
            int limit = IsMapVote ? MapVoteLimit : Rows;
            return row >= 0 && row < limit && index < Menu.Items.Count &&
                (!IsMapVote || !IsExtraVoteOption(Menu.Items[index].Key)) ? index : -1;
        }

        internal int FindItem(string key)
        {
            for (int index = 0; index < Menu.Items.Count; index++)
                if (Menu.Items[index].Key == key)
                    return index;

            return -1;
        }
    }

    private sealed class MenuView(Owner owner, CCSPlayerController player, Page page)
    {
        internal Owner Owner { get; } = owner;
        internal CCSPlayerController Player { get; } = player;
        internal int Slot { get; } = player.Slot;
        internal uint PlayerId { get; } = player.EntityHandle.Raw;
        internal Page RootPage { get; } = page;
        internal Page Current { get; set; } = page;
        internal Stack<Page> Parents { get; } = new();
        internal CCSCustomHudLayout? Layout { get; set; }
        internal uint LayoutId { get; set; }
        internal PanoramaHud Hud { get; set; } = new();
        internal bool Finished { get; set; }
        internal bool ChoiceLocked { get; set; }
        internal bool Captured { get; set; }
        internal Timer? CloseTimer { get; set; }
        internal uint? FrozenPawnId { get; set; }
        internal MoveType_t? PreviousMove { get; set; }
        internal MoveType_t? AppliedMove { get; set; }
        internal string?[] Previews { get; } = new string?[Rows];
        internal PanoramaControlMode Mode => RootPage.Menu.Mode;
        internal bool Keyboard => Mode is PanoramaControlMode.Wasd or PanoramaControlMode.Both;
        internal bool Mouse => Mode is PanoramaControlMode.Mouse or PanoramaControlMode.Both;
    }

    private sealed class PanelView(Owner owner, CCSPlayerController player, PanoramaPanelDefinition definition,
        string resource, CCSCustomHudLayout layout)
    {
        internal Owner Owner { get; } = owner;
        internal CCSPlayerController Player { get; } = player;
        internal int Slot { get; } = player.Slot;
        internal uint PlayerId { get; } = player.EntityHandle.Raw;
        internal PanoramaPanelDefinition Definition { get; } = definition;
        internal string Resource { get; } = resource;
        internal CCSCustomHudLayout Layout { get; } = layout;
        internal uint LayoutId { get; } = layout.EntityHandle.Raw;
        internal PanoramaHud Hud { get; } = new();
        internal Timer? Timer { get; set; }
        internal bool Interactive => Definition.CaptureInput || Definition.Clicked != null;
    }

    private readonly Dictionary<int, MenuView> menus = new();
    private readonly Dictionary<(int Slot, string Resource, string PanelId), PanelView> panels = new();
    private readonly Dictionary<(string Resource, bool Menu), CCSCustomHudLayout> layouts = new();
    private Owner? builtIn;
    private Timer? clock;
    internal IEnumerable<CCSPlayerController> KeyboardPlayers => menus.Values
        .Where(view => view.Keyboard && Valid(view.Player)).Select(view => view.Player);
    internal bool HasKeyboard => menus.Values.Any(view => view.Keyboard);

    public IPanoramaOwner AcquireOwner() => new Owner(this);

    internal bool Busy(CCSPlayerController player) => GetInputState(player).Interactive;
    internal bool IsOpen(CCSPlayerController player) => Find(player) != null;
    internal bool IsBuiltInOpen(CCSPlayerController player) => Find(player)?.Owner == builtIn && builtIn != null;
    internal bool HasLegacy(IWasdMenu menu) => menus.Values.Any(view => view.RootPage.Legacy == menu);

    public MenuInputState GetInputState(CCSPlayerController player)
    {
        if (!player.IsValid)
            return default;
        var menu = Find(player);
        var existing = WASDMenu.Players.GetValueOrDefault(player.Slot);
        bool old = existing?.player?.Handle == player.Handle && existing.ActiveMenu;
        bool panel = panels.Values.Any(view => view.Interactive && Matches(player, view.PlayerId));
        bool captured = menu?.Captured == true ||
            panels.Values.Any(view => view.Definition.CaptureInput && Matches(player, view.PlayerId));
        return new(old, menu != null, old || menu != null || panel, captured);
    }

    private static bool Matches(CEntityInstance entity, uint id) =>
        entity.IsValid && entity.EntityHandle.Raw == id;

    private static bool Valid(CCSPlayerController player) => player.IsValid && !player.IsBot && !player.IsHLTV &&
        player.Connected == PlayerConnectedState.Connected;

    private MenuView? Find(CCSPlayerController player) =>
        player.IsValid && menus.TryGetValue(player.Slot, out var menu) && Matches(player, menu.PlayerId) ? menu : null;

    private static string Resource(string template)
    {
        if (!template.Contains('/'))
            template = $"panorama/layout/custom_game/{template}";
        return template.EndsWith(".xml", StringComparison.Ordinal) ? template : template + ".xml";
    }

    private static bool ValidResource(string resource) =>
        resource.StartsWith("panorama/layout/", StringComparison.Ordinal) &&
        resource.EndsWith(".xml", StringComparison.Ordinal) && !resource.Split('/').Any(part => part is "" or "." or "..") &&
        resource.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '.' or '_' or '-');

    private CCSCustomHudLayout? Shared(string resource, bool menu)
    {
        var key = (resource, menu);
        if (layouts.TryGetValue(key, out var existing) && existing.IsValid)
            return existing;

        var result = PanoramaHud.Create(resource);
        if (result != null)
            layouts[key] = result;
        return result;
    }

    private PanoramaOpenResult Open(Owner owner, CCSPlayerController player, PanoramaMenuDefinition definition, IWasdMenu? legacy)
    {
        if (owner.Disposed)
            return PanoramaOpenResult.Disabled;
        if (!Valid(player))
            return PanoramaOpenResult.InvalidPlayer;
        if (Busy(player))
            return PanoramaOpenResult.Busy;
        if (!Enum.IsDefined(definition.Mode) || !ValidResource(Resource(definition.Template)))
            return PanoramaOpenResult.Unavailable;

        var menu = new MenuView(owner, player, new Page(definition, legacy));
        if (!NewLayout(menu))
            return PanoramaOpenResult.Unavailable;

        menus.Add(player.Slot, menu);
        if (definition.FreezePlayer && player.PlayerPawn.Value is { IsValid: true } pawn)
        {
            menu.FrozenPawnId = pawn.EntityHandle.Raw;
            menu.PreviousMove = pawn.MoveType;
            player.Freeze(plugin.Config.MenuSettings.FreezeMode);
            menu.AppliedMove = pawn.MoveType;
        }

        try
        {
            Paint(menu);
        }
        catch (Exception exception)
        {
            plugin.Logger.LogError(exception, "Could not initialise Panorama menu");
            Close(menu);
            return PanoramaOpenResult.Unavailable;
        }
        if (menu.Keyboard)
            plugin.wASDMenu.SeedButtons(player);
        SyncClock();
        plugin.KeyboardMenusChanged();
        return PanoramaOpenResult.Opened;
    }

    private bool NewLayout(MenuView menu)
    {
        string resource = Resource(menu.Current.Menu.Template);
        var replacement = menu.Mouse ? PanoramaHud.Create(resource) : Shared(resource, true);
        if (replacement is not { IsValid: true })
            return false;

        ReleaseLayout(menu);
        menu.Layout = replacement;
        menu.LayoutId = replacement.EntityHandle.Raw;
        menu.Hud = new PanoramaHud();
        Array.Clear(menu.Previews);
        if (menu.Mouse)
        {
            replacement.SetInputCaptureEnabled(menu.Player, true);
            menu.Captured = true;
        }
        return true;
    }

    private void ReleaseLayout(MenuView view)
    {
        if (view.Layout is { } layout && Matches(layout, view.LayoutId))
        {
            if (Matches(view.Player, view.PlayerId))
            {
                if (view.Captured)
                    layout.SetInputCaptureEnabled(view.Player, false);
                view.Hud.Clear(layout, view.Player);
            }
            if (view.Mouse)
                layout.Remove();
        }
        view.Captured = false;
        view.Layout = null;
    }

    private void Close(MenuView view)
    {
        menus.Remove(view.Slot);
        view.CloseTimer?.Kill();
        ReleaseLayout(view);
        if (Matches(view.Player, view.PlayerId) && view.FrozenPawnId is { } saved &&
            view.Player.PlayerPawn.Value is { } current && Matches(current, saved) &&
            view.PreviousMove is { } previous && view.AppliedMove is { } applied &&
            previous != applied && current.MoveType == applied)
            current.ChangeMovetype(previous);
        plugin.wASDMenu.ClearButtons(view.Slot);
        SyncClock();
        plugin.KeyboardMenusChanged();
    }

    internal bool CloseBuiltIn(CCSPlayerController player)
    {
        if (!IsBuiltInOpen(player) || Find(player) is not { } menu)
            return false;
        Close(menu);
        return true;
    }

    internal void CloseLegacy(IWasdMenu menu)
    {
        foreach (var view in menus.Values.Where(view => view.RootPage.Legacy == menu).ToArray())
            Close(view);
    }

    private void SyncClock()
    {
        if (menus.Values.Any(view => !view.Finished && view.RootPage.Menu.SecondsRemaining != null))
        {
            clock ??= plugin.AddTimer(1, () =>
            {
                foreach (var view in menus.Values.Where(view => !view.Finished && view.RootPage.Menu.SecondsRemaining != null).ToArray())
                    Paint(view);
            }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        }
        else if (clock != null)
        {
            clock.Kill();
            clock = null;
        }
    }

    internal void FinishLegacy(IWasdMenu menu, bool keep)
    {
        if (!keep)
        {
            CloseLegacy(menu);
            return;
        }

        foreach (var view in menus.Values.Where(view => view.RootPage.Legacy == menu).ToArray())
        {
            if (view.Finished)
                continue;
            view.Finished = true;
            Paint(view);
            view.CloseTimer = plugin.AddTimer(3, () =>
            {
                if (Find(view.Player) != view)
                    return;
                view.CloseTimer = null;
                Close(view);
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }
        SyncClock();
    }

    internal bool SetVoted(CCSPlayerController player, IWasdMenu? menu, bool voted)
    {
        if (menu == null || Find(player) is not { } view || view.RootPage.Legacy != menu || view.Finished)
            return false;
        if (view.ChoiceLocked && !voted && view.Mouse && !NewLayout(view))
            return false;
        view.ChoiceLocked = voted;
        Paint(view);
        return true;
    }

    internal void Disconnect(int slot)
    {
        if (menus.TryGetValue(slot, out var view))
            Close(view);
        foreach (var panel in panels.Values.Where(panel => panel.Slot == slot).ToArray())
            Close(panel);
    }

    internal void Reset()
    {
        foreach (var view in menus.Values.ToArray())
            Close(view);
        foreach (var panel in panels.Values.ToArray())
            Close(panel);
        foreach (var layout in layouts.Values.Where(layout => layout.IsValid))
            layout.Remove();
        layouts.Clear();
    }

    private void CloseOwner(Owner owner)
    {
        foreach (var view in menus.Values.Where(view => view.Owner == owner).ToArray())
            Close(view);
        foreach (var panel in panels.Values.Where(panel => panel.Owner == owner).ToArray())
            Close(panel);
    }

    internal void RefreshBuiltIn()
    {
        if (builtIn != null)
            Refresh(null, builtIn);
    }

    private void Refresh(PanoramaMenuDefinition? menu, Owner owner)
    {
        foreach (var view in menus.Values.Where(v => v.Owner == owner && !v.Finished &&
            (menu == null || ReferenceEquals(v.Current.Menu, menu) || ReferenceEquals(v.RootPage.Menu, menu))).ToArray())
            Paint(view);
    }

    internal PanoramaOpenResult OpenBuiltIn(CCSPlayerController player, IWasdMenu legacy)
    {
        builtIn ??= new Owner(this);
        return Open(builtIn, player, Adapt(legacy), legacy);
    }

    internal bool OpenBuiltInSubmenu(CCSPlayerController player, IWasdMenu legacy)
    {
        if (!IsBuiltInOpen(player) || Find(player) is not { } view ||
            !ReferenceEquals(legacy.Prev?.Value.Parent, view.Current.Legacy))
            return false;
        Push(view, Adapt(legacy), legacy);
        return true;
    }

    internal bool ReplaceBuiltInPage(CCSPlayerController player, IWasdMenu legacy)
    {
        if (!IsBuiltInOpen(player) || Find(player) is not { } view || view.Parents.Count == 0)
            return false;

        var previous = view.Current;
        view.Current = new Page(Adapt(legacy), legacy);
        if (!NewLayout(view))
        {
            view.Current = previous;
            return false;
        }
        Paint(view);
        return true;
    }

    private PanoramaMenuDefinition Adapt(IWasdMenu legacy)
    {
        var adapter = legacy as PanoramaMenu;
        bool thumbnails = adapter?.ShowMapPreviews == true && plugin.Config.MenuSettings.ShowMapThumbnails;
        IEnumerable<IWasdMenuOption> options = legacy.Options ?? [];
        if (adapter?.IsMapVote == true)
            options = options.OrderBy(option => IsExtraVoteOption(option.Key));
        var items = options.Select(option =>
        {
            string? preview = null;
            if (thumbnails && option.Key is { } key && key is not ("extend.map" or "novote.line" or "ggmc.stop"))
            {
                var image = plugin.GetPanoramaPreview(key);
                preview = image == null ? "preview-default" :
                    "preview-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(image.AbsoluteUri)));
            }
            return new PanoramaMenuItem(option.Key ?? option.Index.ToString(), player => adapter?.ItemText?.Invoke(player, option) ??
                option.OptionDisplay ?? "")
            {
                IsAvailable = player => option.DisableOption == DisableOption.None &&
                    (adapter?.CanSelect?.Invoke(player) ?? true),
                Selected = (player, _) => option.OnChoose?.Invoke(player, option),
                Count = legacy is WasdMenu { DisplayOptionsCount: true } ? () => option.Count : null,
                PreviewClass = preview
            };
        }).ToArray();
        return new(adapter?.Template ?? Admin, plugin.Config.MenuSettings.GetPanoramaControlMode(),
            player => adapter?.TitleText?.Invoke(player) ?? legacy.Title)
        {
            FreezePlayer = legacy is WasdMenu { FreezePlayer: true },
            Items = items,
            SecondsRemaining = adapter?.SecondsRemaining
        };
    }

    private static bool IsExtraVoteOption(string? key) => key is "novote.line" or "extend.map";

    private void Push(MenuView view, PanoramaMenuDefinition menu, IWasdMenu? legacy = null)
    {
        if (view.Finished || view.ChoiceLocked || !ValidResource(Resource(menu.Template)))
            return;
        var previous = view.Current;
        view.Current = new Page(menu, legacy);
        if (!NewLayout(view))
        {
            view.Current = previous;
            return;
        }

        view.Parents.Push(previous);
        Paint(view);
    }

    internal bool Back(CCSPlayerController player)
    {
        if (!IsBuiltInOpen(player) || Find(player) is not { } view)
            return false;
        Back(view);
        return true;
    }

    private void Back(MenuView view)
    {
        if (!view.Parents.TryPeek(out var parent) || view.Finished || view.ChoiceLocked)
            return;

        var previous = view.Current;
        view.Current = parent;
        if (!NewLayout(view))
        {
            view.Current = previous;
            return;
        }
        view.Parents.Pop();
        Paint(view);
    }

    internal void Key(CCSPlayerController player, string action)
    {
        if (Find(player) is not { Keyboard: true } view)
            return;
        if (action == "close")
            Close(view);
        else if (view.Finished || view.ChoiceLocked)
            return;
        else if (action == "back")
            Back(view);
        else if (action == "select")
            Select(view, view.Current.Position);
        else
            Move(view, view.Current.Position + (action == "up" ? -1 : 1), false);
    }

    private void Move(MenuView view, int position, bool byPage)
    {
        var page = view.Current;
        if (view.Finished || view.ChoiceLocked || page.Menu.Items.Count == 0)
            return;

        int last = page.Menu.Items.Count - 1;
        position = byPage ? Math.Clamp(position, 0, last) : (position + last + 1) % (last + 1);
        int start = page.IsMapVote ? 0 : position / Rows * Rows;
        if (page.Position == position)
            return;

        view.Current = page with { Start = start, Position = position };
        if (page.Start != start && view.Mouse && !NewLayout(view))
        {
            view.Current = page;
            return;
        }
        Paint(view);
    }

    private void Select(MenuView view, int index)
    {
        if (view.Finished || view.ChoiceLocked || index < 0 || index >= view.Current.Menu.Items.Count)
            return;

        var item = view.Current.Menu.Items[index];
        if ((view.RootPage.Legacy as PanoramaMenu)?.CanSelect?.Invoke(view.Player) == false ||
            item.IsAvailable?.Invoke(view.Player) == false)
            return;
        if (item.Submenu != null)
            Push(view, item.Submenu);
        else
        {
            var page = view.Current;
            item.Selected?.Invoke(view.Player, item.Key);
            if (Find(view.Player) == view && view.Current == page)
            {
                var options = page.Legacy?.Options;
                var legacy = page.IsMapVote ? options?.FirstOrDefault(option => option.Key == item.Key) :
                    options?.ElementAtOrDefault(index);
                if (legacy?.PostSelectAction == PostSelectAction.Close)
                    Close(view);
            }
        }
    }

    internal void Click(CCSPlayerController player, CCSCustomHudLayout layout, string button)
    {
        if (!Valid(player))
            return;
        try
        {
            if (Find(player) is { Mouse: true } view && Matches(layout, view.LayoutId))
            {
                switch (button)
                {
                    case "ggmc-close": Close(view); return;
                    case "ggmc-back": Back(view); return;
                    case "ggmc-vote-skip" when view.Current.IsMapVote:
                        Select(view, view.Current.FindItem("novote.line"));
                        return;
                    case "ggmc-vote-extend" when view.Current.IsMapVote:
                        Select(view, view.Current.FindItem("extend.map"));
                        return;
                    case "ggmc-prev" when !view.Current.IsMapVote && view.Current.Start > 0:
                        Move(view, view.Current.Start - Rows, true);
                        return;
                    case "ggmc-next" when !view.Current.IsMapVote && view.Current.Start + Rows < view.Current.Menu.Items.Count:
                        Move(view, view.Current.Start + Rows, true);
                        return;
                }
                const string row = "ggmc-row-";
                if (button.StartsWith(row, StringComparison.Ordinal) &&
                    int.TryParse(button.AsSpan(row.Length), out int index))
                    Select(view, view.Current.ItemIndexForRow(index));
                return;
            }

            var panel = panels.Values.FirstOrDefault(panel => Matches(player, panel.PlayerId) &&
                panel.Interactive && Matches(layout, panel.LayoutId) && panel.Definition.ButtonIds?.Contains(button) == true);
            if (panel != null && panel.Definition.IsAvailable?.Invoke(player) != false)
                panel.Definition.Clicked?.Invoke(player, button);
        }
        catch (Exception exception)
        {
            plugin.Logger.LogError(exception, "Panorama button action failed");
        }
    }

    private void Paint(MenuView view)
    {
        if (view.Layout is not { } layout || !Matches(layout, view.LayoutId) || !Matches(view.Player, view.PlayerId))
            return;

        var player = view.Player;
        var page = view.Current;
        var menu = page.Menu;
        void Text(string id, string value) => view.Hud.Text(layout, player, id, "value", value);
        void Class(string id, string key, bool active) => view.Hud.Class(layout, player, id, key, active);

        Text("ggmc-title", menu.Title(player));
        var cfg = plugin.Config.MenuSettings;
        var local = plugin._localizer;
        using (new WithTemporaryCulture(player.GetLanguage()))
        {
            Text("ggmc-controls", view.Keyboard
                ? view.Finished || view.ChoiceLocked
                    ? $"[{cfg.Exit}] {local["menu.exit"]}"
                    : $"[{cfg.ScrollUp}/{cfg.ScrollDown}] {local["menu.move"]}   " +
                        $"[{cfg.Choose}] {local["menu.select"]}   " +
                        (view.Parents.Count == 0 ? "" : $"[{cfg.Back}] {local["menu.go_back"]}   ") +
                        $"[{cfg.Exit}] {local["menu.exit"]}"
                : "");
            Text("ggmc-close-label", local["menu.exit"]);
            Text("ggmc-back-label", local["menu.go_back"]);
        }
        Class("ggmc-controls", "shown", view.Keyboard);
        Class(Root, "mouse", view.Mouse);
        Class(Root, "ggmc-map-vote", page.IsMapVote);
        Class("ggmc-back", "shown", view.Mouse && !view.ChoiceLocked && !view.Finished && view.Parents.Count > 0);
        Class("ggmc-close", "shown", view.Mouse);
        Class("ggmc-prev", "shown", view.Mouse && !view.ChoiceLocked && !view.Finished && page.Start > 0);
        Class("ggmc-next", "shown", !page.IsMapVote && view.Mouse && !view.ChoiceLocked && !view.Finished && page.Start + Rows < menu.Items.Count);
        int? seconds = view.Finished ? 0 : menu.SecondsRemaining?.Invoke();
        Text("ggmc-timer", seconds?.ToString() ?? "");
        Class("ggmc-timer", "shown", menu.SecondsRemaining != null);
        void PaintItem(string id, int index, PanoramaMenuItem? item)
        {
            Class(id, "shown", item != null);
            Class(id, "selected", item != null && view.Keyboard && index == page.Position);
            Class(id, "disabled", item == null || view.Finished || view.ChoiceLocked || item.IsAvailable?.Invoke(player) == false);
            Text(id + "-name", item?.Text(player) ?? "");
            var count = item?.Count?.Invoke();
            Text(id + "-count", count?.ToString() ?? "");
            Class(id + "-count", "shown", count.HasValue);
        }

        for (int row = 0; row < Rows; ++row)
        {
            int index = page.ItemIndexForRow(row);
            var item = index >= 0 ? menu.Items[index] : null;
            string id = $"ggmc-row-{row}";
            PaintItem(id, index, item);
            if (menu.Template != Maps)
                continue;
            var preview = item?.PreviewClass;
            Class(id + "-preview", "shown", preview != null);
            if (view.Previews[row] == preview)
                continue;
            if (view.Previews[row] is { } oldPreview)
                Class(id + "-preview", oldPreview, false);
            if (preview != null)
                Class(id + "-preview", preview, true);
            view.Previews[row] = preview;
        }
        if (page.IsMapVote)
        {
            int skip = page.FindItem("novote.line");
            int extend = page.FindItem("extend.map");
            Class("ggmc-vote-extras", "shown", skip >= 0 || extend >= 0);
            PaintItem("ggmc-vote-skip", skip, skip >= 0 ? menu.Items[skip] : null);
            PaintItem("ggmc-vote-extend", extend, extend >= 0 ? menu.Items[extend] : null);
        }
        Class(Root, "shown", true);
    }

    private PanelView? FindPanel(Owner owner, CCSPlayerController player, PanoramaPanelDefinition definition)
    {
        var key = (player.Slot, Resource(definition.Resource), definition.PanelId);
        return panels.TryGetValue(key, out var view) && view.Owner == owner && Matches(player, view.PlayerId)
            ? view : null;
    }

    private PanoramaOpenResult ShowPanel(Owner owner, CCSPlayerController player, PanoramaPanelDefinition definition,
        IReadOnlyCollection<PanoramaPanelText> text)
    {
        if (owner.Disposed)
            return PanoramaOpenResult.Disabled;
        if (!Valid(player))
            return PanoramaOpenResult.InvalidPlayer;
        string resource = Resource(definition.Resource);
        if (definition.IsAvailable?.Invoke(player) == false)
            return PanoramaOpenResult.Unavailable;
        if (string.IsNullOrWhiteSpace(definition.PanelId) || !ValidResource(resource) ||
            definition.ButtonIds?.Any(id => !OwnsElement(definition.PanelId, id)) == true ||
            text.Any(element => !OwnsElement(definition.PanelId, element.ElementId)))
            return PanoramaOpenResult.Unavailable;
        var key = (player.Slot, resource, definition.PanelId);
        bool interactive = definition.CaptureInput || definition.Clicked != null;
        if (panels.ContainsKey(key) || interactive && Busy(player))
            return PanoramaOpenResult.Busy;

        var layout = interactive ? PanoramaHud.Create(resource) : Shared(resource, false);
        if (layout == null)
            return PanoramaOpenResult.Unavailable;

        var view = new PanelView(owner, player, definition, resource, layout);
        panels.Add(key, view);
        UpdatePanel(view, text);
        view.Hud.Class(layout, player, definition.PanelId, "shown", true);
        if (definition.CaptureInput)
            layout.SetInputCaptureEnabled(player, true);
        if (definition.Duration is { TotalSeconds: > 0 } duration)
            view.Timer = plugin.AddTimer((float)duration.TotalSeconds, () =>
            {
                if (FindPanel(owner, player, definition) != view)
                    return;
                view.Timer = null;
                Close(view);
            }, TimerFlags.STOP_ON_MAPCHANGE);

        return PanoramaOpenResult.Opened;
    }

    private static void UpdatePanel(PanelView view, IReadOnlyCollection<PanoramaPanelText> text)
    {
        if (Matches(view.Layout, view.LayoutId) && Matches(view.Player, view.PlayerId))
            foreach (var element in text)
                if (OwnsElement(view.Definition.PanelId, element.ElementId))
                    view.Hud.Text(view.Layout, view.Player, element.ElementId, element.Variable, element.Value);
    }

    private static bool OwnsElement(string panelId, string elementId) =>
        elementId == panelId || elementId.StartsWith(panelId + "-", StringComparison.Ordinal);

    private void Close(PanelView view)
    {
        panels.Remove((view.Slot, view.Resource, view.Definition.PanelId));
        view.Timer?.Kill();
        if (!Matches(view.Layout, view.LayoutId))
            return;
        if (Matches(view.Player, view.PlayerId))
        {
            if (view.Definition.CaptureInput)
                view.Layout.SetInputCaptureEnabled(view.Player, false);
            view.Hud.Clear(view.Layout, view.Player);
        }
        if (view.Interactive)
            view.Layout.Remove();
    }
}
