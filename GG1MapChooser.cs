using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using CTimer = System.Threading.Timer;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Timers;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Listeners;
using MapChooserAPI;
using Microsoft.VisualBasic;
using McMaster.NETCore.Plugins;

namespace MapChooser;

public class MapChooser : BasePlugin, IPluginConfig<MCConfig>
{
    public override string ModuleName => "GG1_MapChooser";
    public override string ModuleVersion => "v1.8.1";
    public override string ModuleAuthor => "Sergey";
    public override string ModuleDescription => "Map chooser, voting, rtv, nominate, etc.";
    public MCCoreAPI MCCoreAPI { get; set; } = null!;
    public static PluginCapability<MCIAPI> MCAPICapability { get; } = new("ggmc:api");
    public static PluginCapability<IWasdMenuManager> WasdMenuManagerCapability = new("ggmc:wasdmanager");
    public readonly IStringLocalizer<MapChooser> _localizer;
    public MaxRoundsManager roundsManager;
    private TimerManager2 _timerManager;
    private Timer? timersLog = null;
    public WebhookService webhookService;
    public string WebhookNextMapMessagePath = "";
    public MapChooser(IStringLocalizer<MapChooser> localizer)
    {
        _localizer = localizer;
        roundsManager = new(this);
        _timerManager = new(this);
        webhookService = new(this);
        wASDMenu = new(this);
        wasdMenuManager = new(this);
        Panorama = new(this);
    }
    public MCConfig Config { get; set; } = new();
    public void OnConfigParsed(MCConfig config)
    {
        Config = config;
        if (!Panorama.Enabled)
            Panorama.Reset();
        panoramaPreviews = null;
        if (Config.VoteSettings.MapsInVote < 1)
        {
            Config.VoteSettings.MapsInVote = 5;
            Logger.LogInformation("Set MapsInVote to 5 on plugin load because of an error in config.");
        }
        if (Config.WinDrawSettings.ChangeMapAfterWinDraw && Config.VoteSettings.ChangeMapAfterVote)
        {
            Logger.LogWarning("ChangeMapAfterWinDraw may not work because ChangeMapAfterVote set true");
        }
        roundsManager.InitialiseMap();
        if (Config.TimeLimitSettings.VoteDependsOnTimeLimit)
        {
            if (Config.TimeLimitSettings.TriggerSecondsBeforeEnd < (Config.VoteSettings.VotingTime + 6))
            {
                Config.TimeLimitSettings.TriggerSecondsBeforeEnd = Config.VoteSettings.VotingTime + 6;
                Logger.LogInformation($"VoteDependsOnTimeLimit: TriggerSecondsBeforeEnd updates to {Config.VoteSettings.VotingTime + 6} which is minimum value for VotingTime {Config.VoteSettings.VotingTime} in config plus time to change the map.");
            }
        }
        _poolVoteConfigInvalid = Config.TimeLimitSettings.VoteDependsOnTimeLimit == Config.WinDrawSettings.VoteDependsOnRoundWins;
        if (_poolVoteConfigInvalid && Config.PoolVoteSettings.Enable)
        {
            Logger.LogWarning("Pool vote disabled: TimeLimit and RoundWins vote modes must not be both enabled or both disabled.");
        }
        BuildLowPlayerMapIndex();
        UpdateLowPlayerMode(false);
        wASDMenu.ReadButtons();
    }
    public bool mapChangedOnStart = false;
    private Random random = new();
    private string mapsFilePath = "";
    private Dictionary<string, Uri>? panoramaPreviews;

    internal MapVoteHud MapVoteHud { get; } = new();
    internal PanoramaMenuManager Panorama { get; }
    internal void KeyboardMenusChanged() => wASDMenu.SyncTick();

    private string PanoramaText(CCSPlayerController player, string key)
    {
        using var culture = new WithTemporaryCulture(player.GetLanguage());
        return _localizer[key];
    }

    private bool AdminPanorama(string? existingMode) => string.Equals(
        Panorama.Enabled && !string.IsNullOrWhiteSpace(Config.MenuSettings.MapChooserAdminMenu)
            ? Config.MenuSettings.MapChooserAdminMenu.Trim() : existingMode?.Trim(),
        "panorama", StringComparison.OrdinalIgnoreCase);

    private static bool CanChangeMaps(CCSPlayerController player) =>
        AdminManager.PlayerHasPermissions(player, "@css/changemap");

    private string MenuMapKey(CCSPlayerController player, IWasdMenuOption option) =>
        Panorama.IsBuiltInOpen(player) && !string.IsNullOrEmpty(option.Key)
            ? option.Key : ClearSuffix(option.OptionDisplay ?? "");

    private void CloseAfterMapVote(CCSPlayerController player)
    {
        if (Config.VoteSettings.EndMapVoteKeepPanorama && Panorama.SetVoted(player, GlobalWASDMenu, true))
            return;
        wASDMenu.manager.CloseMenu(player);
    }
    public Dictionary<string, MapInfo> Maps_from_List = new Dictionary<string, MapInfo>();
    private Dictionary<string, Dictionary<string, MapInfo>> MapPools = new Dictionary<string, Dictionary<string, MapInfo>>(StringComparer.OrdinalIgnoreCase);
    private string ActivePoolName = "";
    private Dictionary<string, string> DisplayNameToKeyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> LowDisplayNameToKeyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private List<string> maplist = new();
    private List<string> nominatedMaps = new();
    private List<string> mapsToVote = new List<string>();
    public static Dictionary<int, string> votePlayers = new Dictionary<int, string>();
    private int mapstotal = 0;
    private bool canVote { get; set; } = false;
    private bool canRtv { get; set; } = false;
    private int rtv_need_more { get; set; }
    private DateTime rtvCooldownStartTime;
    private int rtvCoolDownDuration;
    private int rtvRestartProblems = 0;
    private bool canPoolVote { get; set; } = true;
    private int poolvote_need_more { get; set; }
    private DateTime poolVoteCooldownStartTime;
    private int poolVoteCoolDownDuration;
    private int poolVoteRestartProblems = 0;
    public bool IsPoolVoteInProgress { get; set; } = false;
    private bool _poolVoteConfigInvalid = false;
    private bool _mapVoteQueued = false;
    private bool _runVoteRoundEnd = false;
    private Timer? changeRequested = null;
    private Timer? voteEndChange = null;
    private Timer? voteEndTimer = null;
    private DateTime lastRoundStartEventTime = DateTime.MinValue;
    private int RestartProblems = 0;
    public bool MapIsChanging = false;
    public bool IsVoteInProgress { get; set; } = false;
    private Timer? _timeLimitTimer = null;
    private bool _timeLimitTimerStarted = false; // Variable to check if timeLimit timer is started
    private DateTime _timeLimitStartTime;    // Variable to store the start time of timeLimit timer
    private float _timeLimitDuration; // Variable to store the duration of timeLimit timer
    private Timer? _timeLimitMapChangeTimer = null;
    private bool _timeLimitVoteRoundStart = false;
    private bool _timeLimitVoteRoundEnd = false;
    private float TimeLimitValue;
    private int TimeLimitExtends; // number of times when TimeLimit was extended to not allow it more than 2 times.
    private DateTime timeLimitStartEventTime = DateTime.MinValue;
    public ChatMenu? GlobalChatMenu { get; set; } = null;
    public IWasdMenu? GlobalWASDMenu { get; set; } = null;
    public ChatMenu? PoolChatMenu { get; set; } = null;
    public IWasdMenu? PoolWASDMenu { get; set; } = null;
    public WASDMenu wASDMenu { get; set; }
    //    public WasdMenuMM WASDMenuMM { get; set; }
    private Dictionary<string, int> optionCounts = new Dictionary<string, int>();
    private Dictionary<string, int> poolOptionCounts = new Dictionary<string, int>();
    private Timer? voteTimer = null;
    private Timer? voteResultTimer = null;
    private Timer? poolVoteTimer = null;
    private Dictionary<int, string> poolVotePlayers = new Dictionary<int, string>();
    //    public string EmergencyMap { get; set; } = "";
    private Player[] players = new Player[65];
    int timeToVote = 20;
    int VotesCounter = 0;
    private int _votedMap;
    private string NoMapcycle = "[GGMC] Could not load mapcycle! Change Map will not work";
    private string? _selectedMap;
    private string? _roundEndMap;
    private List<string> _playedMaps = new List<string>();
    private List<string> _recentlyNominatedMaps = new List<string>();
    private int _extendMapCount = 0; // Number of times the current map has been extended.
    private bool _lowPlayerModeActive = false;
    public string MapToChange = "";
    private readonly object _timerLock = new object();
    private bool _emptyServerHandled = false;
    public CCSGameRules? gameRules;
    private bool _matchStarted = false;
    public WasdManager wasdMenuManager;
    public override void Load(bool hotReload)
    {
        Logger.LogInformation($"{ModuleVersion}");
        MCCoreAPI = new MCCoreAPI(this);
        if (MCCoreAPI != null)
        {
            Capabilities.RegisterPluginCapability(MCAPICapability, () => MCCoreAPI);
            Logger.LogInformation("GGMC API registered");
        }
        else
        {
            Logger.LogWarning("GGMC API not registered");
        }
        //        wasdMenuManager = new WasdManager(this);
        if (wasdMenuManager != null)
        {
            Capabilities.RegisterPluginCapability(WasdMenuManagerCapability, () => wasdMenuManager);
            Logger.LogInformation("GGMC WASD API registered");
        }
        else
        {
            Logger.LogWarning("wasdMenuManager null and GGMC WASD API not registered");
        }

        WebhookNextMapMessagePath = Server.GameDirectory + "/csgo/addons/counterstrikesharp/configs/plugins/GG1MapChooser/NextMapMessage.json";
        EnsureNextMapMessageFileExists(WebhookNextMapMessagePath);

        mapsFilePath = Server.GameDirectory + "/csgo/cfg/GGMCmaps.json";

        if (!File.Exists(mapsFilePath))
        {
            Console.WriteLine("[GGMC] GGMCmaps.json not found!");
            Logger.LogError("[GGMC] GGMCmaps.json not found!");
            return;
        }
        canVote = ReloadMapcycle();
        if (!canVote)
        {
            Console.WriteLine(NoMapcycle);
            Logger.LogError(NoMapcycle);
            return;
        }
        if (MCCoreAPI != null)
        {
            try
            {
                MCCoreAPI.RaiseCanVoteEvent();
            }
            catch (Exception ex)
            {
                Server.NextFrame(() =>
                {
                    Logger.LogError($"[MC API ERROR] RaiseCanVoteEvent returned exception: {ex.Message}");
                });
            }
        }
        RegisterEventHandler<EventRoundStart>(EventRoundStartHandler);
        RegisterEventHandler<EventRoundEnd>(EventRoundEndHandler);
        RegisterEventHandler<EventRoundAnnounceLastRoundHalf>(EventRoundAnnounceLastRoundHalfHandler);
        RegisterEventHandler<EventRoundAnnounceMatchStart>(EventRoundAnnounceMatchStartHandler);
        RegisterEventHandler<EventRoundAnnounceWarmup>(EventRoundAnnounceWarmupHandler);
        RegisterEventHandler<EventWarmupEnd>(EventWarmupEndHandler);
        RegisterEventHandler<EventCsWinPanelMatch>(EventCsWinPanelMatchHandler);

        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        RegisterListener<Listeners.OnClientPutInServer>(OnClientPutInServer);
        RegisterListener<Listeners.OnClientAuthorized>(OnClientAuthorized);
        RegisterListener<Listeners.OnClientDisconnect>(ClosePanoramaOnDisconnect);
        RegisterListener<Listeners.OnClientDisconnectPost>(OnClientDisconnect);

        Capabilities.RegisterPluginCapability(IPanoramaMenuManager.Capability, () => Panorama);
        RegisterListener<Listeners.OnCustomHudClicked>(Panorama.Click);
        wASDMenu.Load(hotReload);

        if (hotReload)
        {
            mapChangedOnStart = true;
            var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
            if (playerEntities != null && playerEntities.Any())
            {
                foreach (var pl in playerEntities)
                {
                    if (players[pl.Slot] != null)
                        players[pl.Slot] = null!;
                    players[pl.Slot] = new Player
                    {
                        putInServer = true
                    };
                }
            }
        }
    }
    public override void Unload(bool hotReload)
    {
        Panorama.Reset();
        RemoveListener<Listeners.OnCustomHudClicked>(Panorama.Click);
        MapVoteHud.Remove();
        RemoveListener<Listeners.OnClientDisconnect>(ClosePanoramaOnDisconnect);
        RemoveListener<Listeners.OnClientDisconnectPost>(OnClientDisconnect);
        RemoveListener<Listeners.OnClientAuthorized>(OnClientAuthorized);
        RemoveListener<Listeners.OnClientPutInServer>(OnClientPutInServer);
        RemoveListener<Listeners.OnMapStart>(OnMapStart);
        RemoveListener<Listeners.OnMapEnd>(OnMapEnd);
        DeregisterEventHandler<EventRoundStart>(EventRoundStartHandler);
        DeregisterEventHandler<EventRoundEnd>(EventRoundEndHandler);
        DeregisterEventHandler<EventRoundAnnounceLastRoundHalf>(EventRoundAnnounceLastRoundHalfHandler);
        DeregisterEventHandler<EventRoundAnnounceMatchStart>(EventRoundAnnounceMatchStartHandler);
        DeregisterEventHandler<EventRoundAnnounceWarmup>(EventRoundAnnounceWarmupHandler);
        DeregisterEventHandler<EventWarmupEnd>(EventWarmupEndHandler);
        DeregisterEventHandler<EventCsWinPanelMatch>(EventCsWinPanelMatchHandler);

        wASDMenu.Unload(hotReload);
    }
    private void ClosePanoramaOnDisconnect(int slot) => Panorama.Disconnect(slot);

    private void OnClientDisconnect(int slot)
    {
        if (slot < 0 || slot >= players.Length)
        {
            return;
        }

        Panorama.Disconnect(slot);
        wASDMenu.Forget(slot);
        Player? disconnectedPlayer = players[slot];
        bool wasPutInServer = disconnectedPlayer?.putInServer == true;
        string proposedMaps = disconnectedPlayer?.HasProposedMaps() == true
            ? disconnectedPlayer.ProposedMaps
            : string.Empty;

        players[slot] = null!;
        HandleClientDisconnect(wasPutInServer, proposedMaps);
    }

    private void HandleClientDisconnect(bool wasPutInServer, string proposedMaps)
    {
        if (canVote && wasPutInServer)
        {
            if (!string.IsNullOrEmpty(proposedMaps))
            {
                nominatedMaps.Remove(proposedMaps);
            }

            bool hasRemainingPlayers = players.Any(player => player?.putInServer == true);
            if (hasRemainingPlayers)
            {
                _emptyServerHandled = false;
                if (Config.RTVSettings.AllowRTV && IsRTVThreshold(false))
                {
                    Logger.LogInformation("Starting RTV because a player disconnected and the threshold was reached.");
                    StartRTV();
                }
            }
            else if (!_emptyServerHandled)
            {
                _emptyServerHandled = true;
                ResetData("On last client disconnect", true);
                if (timersLog != null)
                {
                    try
                    {
                        timersLog.Kill();
                    }
                    catch (System.Exception)
                    {
                    }
                }
                timersLog = null;

                if (Config.OtherSettings.LastDisconnectedChangeMap && changeRequested == null && !MapIsChanging)
                {
                    Logger.LogInformation("Requested a map change after the last player disconnected.");
                    changeRequested = AddTimer(60.0f, Timer_ChangeMapOnEmpty, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
        }

        UpdateLowPlayerMode(true);
    }
    private void OnClientPutInServer(int slot)
    {
        Panorama.Disconnect(slot);
        var p = Utilities.GetPlayerFromSlot(slot);
        if (p != null && p.IsValid && slot < 65 && !p.IsBot && !p.IsHLTV)
        {
            _emptyServerHandled = false;
            if (players[slot] == null)
            {
                players[slot] = new Player();
            }
            players[slot].putInServer = true;
            if (timersLog == null)
            {
                timersLog = AddTimer(5.0f, () =>
                {
                    _timerManager.LogAllTimers();
                }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
            }
            // this is for the case when the first player joined to check if TimeLimit passed but the map was not changed
            if (players.Count(player => player != null && player.putInServer) == 1)
            {
                if (Config.TimeLimitSettings.VoteDependsOnTimeLimit && _timeLimitTimerStarted)
                {
                    TimeSpan comparisonDuration = TimeSpan.FromSeconds(_timeLimitDuration);
                    TimeSpan elapsedTime = DateTime.UtcNow - _timeLimitStartTime;
                    if (elapsedTime > comparisonDuration)
                    {
                        Logger.LogWarning($"{elapsedTime.TotalMinutes} minutes have passed since the timeLimit timer started.");
                        // In 10 seconds start vote
                        _roundEndMap = null;
                        AddTimer(10.0f, () =>
                        {
                            DoAutoMapVote(null!, Config.VoteSettings.VotingTime, SSMC_ChangeMapTime.ChangeMapTime_Now, GetVoteMenuMode());
                        }, TimerFlags.STOP_ON_MAPCHANGE);
                    }
                }
            }
        }
        UpdateLowPlayerMode(true);
    }
    private void OnClientAuthorized(int slot, SteamID id)
    {
        var p = Utilities.GetPlayerFromSlot(slot);
        if (p != null && p.IsValid && slot < 65 && !p.IsBot && !p.IsHLTV)
        {
            if (players[slot] == null)
            {
                players[slot] = new Player();
            }
            mapChangedOnStart = true;
            if (changeRequested != null)
            {
                try
                {
                    SimpleKillTimer(changeRequested);
                }
                catch (System.Exception)
                {
                    Server.NextFrame(() =>
                    {
                        Logger.LogError("Error killing changeRequested timer");
                    });
                }
                changeRequested = null;
            }
        }
    }
    private void OnMapStart(string name)
    {
        _matchStarted = false;
        _timeLimitTimerStarted = false;
        MapIsChanging = false;
        Logger.LogInformation(name + " loaded");
        if (Config.DiscordSettings.DiscordWebhook != "" && Config.DiscordSettings.DiscordMessageMapStart)
            _ = webhookService.SendWebhookMessage(name, GetDisplayName(name));
        ResetData("On Map Start");

        canVote = ReloadMapcycle();
        if (canVote)
        {
            if (MCCoreAPI != null)
            {
                try
                {
                    MCCoreAPI.RaiseCanVoteEvent();
                }
                catch (Exception ex)
                {
                    Server.NextFrame(() =>
                    {
                        Logger.LogError($"[MC API ERROR] RaiseCanVoteEvent returned exception: {ex.Message}");
                    });
                }
            }
            if (Config.OtherSettings.WorkshopMapProblemCheck && MapToChange != "" && !string.Equals(MapToChange, name, StringComparison.OrdinalIgnoreCase)) // case when the server loaded the map different from requested in case the collection is broken, so we need to restart the server to fix the collection
            {
                if (++RestartProblems < 4 && canVote)
                {
                    Logger.LogError($"The problem with changed map. Instead of {MapToChange} loaded {name}. Try to change again");
                    GGMCDoAutoMapChange();
                    return;
                }
                else
                {
                    Logger.LogError($"The problem with changed map more then 3 times. Instead of {MapToChange} loaded {name}. Restart server");
                    Server.ExecuteCommand("sv_cheats 1; restart");
                    return;
                }
            }

            RestartProblems = 0;

            if (Config.VoteSettings.RememberPlayedMaps > 0)
            {
                // 尝试查找地图在 Maps_from_List 中的实际 key
                string playedMapKey = name.ToLower();
                foreach (var mapEntry in Maps_from_List)
                {
                    if (string.Equals(mapEntry.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        playedMapKey = mapEntry.Key.ToLower();
                        break;
                    }
                }

                if (!_playedMaps.Contains(playedMapKey))
                {
                    if (_playedMaps.Count > 0 && _playedMaps.Count >= Config.VoteSettings.RememberPlayedMaps)
                    {
                        _playedMaps.RemoveAt(0);
                    }
                    _playedMaps.Add(playedMapKey);
                }

                string excludedMaps = string.Join(", ", _playedMaps);

                Logger.LogInformation($"Played maps: {excludedMaps}");
            }

            // Log the recent nomination cooldown list.
            if (Config.VoteSettings.RememberNominatedMaps > 0)
            {
                string recentNominated = string.Join(", ", _recentlyNominatedMaps);
                Logger.LogInformation($"Recently nominated maps (cooldown): {recentNominated}");
            }

            if (Config.OtherSettings.RandomMapOnStart && !mapChangedOnStart && changeRequested == null)
            {
                Logger.LogInformation($"OnMapStart Requested map change after the server restarted");
                AddTimer(1.0f, () =>
                {
                    changeRequested = AddTimer((float)Config.OtherSettings.RandomMapOnStartDelay, Timer_ChangeMapOnEmpty, TimerFlags.STOP_ON_MAPCHANGE);
                });
            }
        }
        else
        {
            Console.WriteLine(NoMapcycle);
            Logger.LogError(NoMapcycle);
        }
        gameRules = null;
        UpdateLowPlayerMode(true);
    }
    private void OnMapEnd()
    {
        Panorama.Reset();
        wASDMenu.CloseAll();
        MapVoteHud.Remove();
        Logger.LogInformation("OnMapEnd executed");
        // Both map vote timers use STOP_ON_MAPCHANGE, so only their managed references need clearing here.
        ResetMapVoteTimers(false);
        IsVoteInProgress = false;
        SimpleKillTimer(changeRequested);
        changeRequested = null;
        SimpleKillTimer(_timeLimitTimer);
        _timeLimitTimer = null;
        SimpleKillTimer(_timeLimitMapChangeTimer);
        _timeLimitMapChangeTimer = null;
        KillRTVtimer();
        KillPoolVoteTimer();
        SimpleKillTimer(voteEndTimer);
        voteEndTimer = null;
        SimpleKillTimer(poolVoteTimer);
        poolVoteTimer = null;
        PoolChatMenu = null;
        PoolWASDMenu = null;
        SimpleKillTimer(timersLog);
        timersLog = null;
    }
    public HookResult EventRoundAnnounceWarmupHandler(EventRoundAnnounceWarmup @event, GameEventInfo info)
    {
        if (@event is null)
            return HookResult.Continue;
        Logger.LogInformation("Warmup started");
        return HookResult.Continue;
    }
    public HookResult EventWarmupEndHandler(EventWarmupEnd @event, GameEventInfo info)
    {
        if (@event is null)
            return HookResult.Continue;

        Logger.LogInformation("Warmup End");
        return HookResult.Continue;
    }

    public HookResult EventRoundAnnounceLastRoundHalfHandler(EventRoundAnnounceLastRoundHalf @event, GameEventInfo info)
    {
        if (@event is null)
            return HookResult.Continue;

        roundsManager.LastBeforeHalf = true;
        return HookResult.Continue;
    }
    public HookResult EventRoundAnnounceMatchStartHandler(EventRoundAnnounceMatchStart @event, GameEventInfo info)
    {
        if (@event is null)
            return HookResult.Continue;

        Logger.LogInformation("Match Started");
        roundsManager.ClearRounds();
        return HookResult.Continue;
    }
    public HookResult EventRoundStartHandler(EventRoundStart @event, GameEventInfo info)
    {
        if ((DateTime.Now - lastRoundStartEventTime).TotalSeconds < 3)
            return HookResult.Continue;
        lastRoundStartEventTime = DateTime.Now;
        if (canVote)
        {
            roundsManager.UpdateMaxRoundsValue();
            if (!_matchStarted)
            {
                _matchStarted = true;
                if (Config.RTVSettings.AllowRTV && Config.RTVSettings.RTVDelayFromStart > 0)
                {
                    //                    AddTimer(1.0f, () => {
                    MakeRTVTimer(Config.RTVSettings.RTVDelayFromStart);
                    //                    });
                }
                else if (Config.RTVSettings.AllowRTV && Config.RTVSettings.RTVDelayFromStart <= 0)
                {
                    canRtv = true;
                }
                if (Config.PoolVoteSettings.Enable && !_poolVoteConfigInvalid && Config.PoolVoteSettings.DelayFromStart > 0)
                {
                    MakePoolVoteTimer(Config.PoolVoteSettings.DelayFromStart);
                }
                if (Config.TimeLimitSettings.VoteDependsOnTimeLimit)
                {
                    var TimeLimit = ConVar.Find("mp_timelimit");
                    if (TimeLimit != null)
                    {
                        TimeLimitValue = TimeLimit.GetPrimitiveValue<float>();
                        if (TimeLimitValue > 0)
                        {
                            if (((int)TimeLimitValue * 60) <= Config.TimeLimitSettings.TriggerSecondsBeforeEnd)
                            {
                                Logger.LogError($"Vote Depends On TimeLimit can't be started: map time limit is {TimeLimitValue} min and vote start trigger is {Config.TimeLimitSettings.TriggerSecondsBeforeEnd} seconds before end");
                            }
                            else if (Config.TimeLimitSettings.TriggerSecondsBeforeEnd < (Config.VoteSettings.VotingTime + 6))
                            {
                                Logger.LogError($"Vote Depends On TimeLimit can't be started: Vote should be finished before the end of the map, but vote start trigger is {Config.TimeLimitSettings.TriggerSecondsBeforeEnd} seconds and Vote time is {Config.VoteSettings.VotingTime} + 6 sec to change the map");
                            }
                            else
                            {
                                float timerTime = (float)((TimeLimitValue * 60) - Config.TimeLimitSettings.TriggerSecondsBeforeEnd);
                                Logger.LogInformation($"MapStart: Vote timer started for {timerTime} seconds, {Config.TimeLimitSettings.TriggerSecondsBeforeEnd} seconds before end.");
                                StartOrRestartTimeLimitTimer(timerTime);
                                timeLimitStartEventTime = DateTime.Now;
                            }
                        }
                        else
                        {
                            Logger.LogError("TimeLimit is 0, can't start TimeLimit Timer");
                        }
                    }
                    else
                    {
                        Logger.LogError("TimeLimit cvar is not found, can't start TimeLimit Timer");
                    }
                }
            }
            if (!IsVoteInProgress && !roundsManager.WarmupRunning && roundsManager.CheckMaxRounds() && !_runVoteRoundEnd)
            {
                Logger.LogInformation("Time to vote because of CheckMaxRounds");
                if (Config.WinDrawSettings.TriggerRoundsBeforeEndVoteAtRoundStart)
                {
                    if (Config.WinDrawSettings.TriggerVoteAtRoundStartSecondsFromStart > 0)
                    {
                        AddTimer((float)Config.WinDrawSettings.TriggerVoteAtRoundStartSecondsFromStart, () =>
                        {
                            Logger.LogInformation("Vote started");
                            StartVote();
                        }, TimerFlags.STOP_ON_MAPCHANGE);
                    }
                    else
                    {
                        Logger.LogInformation("Vote started");
                        StartVote();
                    }
                }
                else
                {
                    _runVoteRoundEnd = true; //StartVote will be called at round end
                    Logger.LogInformation("Vote will be started at the Round End");
                }
            }
            else if (_timeLimitVoteRoundStart)
            {
                _timeLimitVoteRoundStart = false;
                Logger.LogInformation("Vote started from TimeLimit at Round Start");

                if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
                {
                    var delay = Config.OtherSettings.DelayBeforeChangeSeconds - 5.0f; // 5 seconds to the map change
                    if (delay < 1)
                        delay = 1.0f;
                    TimeLimitChangeMapTimerClear();
                    _timeLimitMapChangeTimer = AddTimer((float)(Config.VoteSettings.VotingTime + delay), TimeLimitChangeMapTimer, TimerFlags.STOP_ON_MAPCHANGE);
                    Logger.LogInformation($"Start MapChange timer in {Config.VoteSettings.VotingTime + delay} sec.");
                }
                StartVote();
            }
            else
            {
                Logger.LogInformation($"Round start, canVote {(canVote ? "True" : "False")}, Warmup {(roundsManager.WarmupRunning ? "True" : "False")} ");
            }
        }
        else
        {
            Logger.LogError("Can't vote");
        }
        return HookResult.Continue;
    }
    public HookResult EventRoundEndHandler(EventRoundEnd @event, GameEventInfo info)
    {
        if (@event is null)
            return HookResult.Continue;
        CsTeam? winner = Enum.IsDefined(typeof(CsTeam), (byte)@event.Winner) ? (CsTeam)@event.Winner : null;
        if (winner is not null)
            roundsManager.RoundWin(winner.Value);

        if (roundsManager.LastBeforeHalf)
            roundsManager.SwapScores();

        roundsManager.LastBeforeHalf = false;
        if (_runVoteRoundEnd)
        {
            Logger.LogInformation("Win/Draw Vote started at the Round End");
            _runVoteRoundEnd = false;
            StartVote();
        }
        else if (_timeLimitVoteRoundEnd)
        {
            Logger.LogInformation("TimeLimit Vote started at the Round End");
            _timeLimitVoteRoundEnd = false;
            if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
            {
                TimeLimitChangeMapTimerClear();
                var delay = Config.OtherSettings.DelayBeforeChangeSeconds - 5.0f; // 5 seconds to the map change
                if (delay < 1)
                    delay = 1.0f;
                _timeLimitMapChangeTimer = AddTimer((float)(Config.VoteSettings.VotingTime + delay), TimeLimitChangeMapTimer, TimerFlags.STOP_ON_MAPCHANGE); // 5 seconds to the map change process plus 1 sec extra
                Logger.LogInformation($"Start MapChange timer in {Config.VoteSettings.VotingTime + delay} sec.");
            }
            StartVote();
        }
        return HookResult.Continue;
    }
    public HookResult EventCsWinPanelMatchHandler(EventCsWinPanelMatch @event, GameEventInfo info)
    {
        if (canVote && Config.WinDrawSettings.ChangeMapAfterWinDraw)
        {
            if (!string.IsNullOrEmpty(_roundEndMap))
            {
                string mapNameToChange = _roundEndMap;
                var delay = Config.OtherSettings.DelayBeforeChangeSeconds - 5.0f;
                if (delay < 1)
                    delay = 1.0f;
                Logger.LogInformation($"EventCsWinPanelMatch: plugin is responsible for map change, delay for {delay} seconds before the change of map.");

                // ********************** maybe add check if the timer started...
                AddTimer(delay, () =>
                {
                    if (!string.IsNullOrEmpty(mapNameToChange))
                    {
                        DoMapChange(mapNameToChange, SSMC_ChangeMapTime.ChangeMapTime_Now);
                    }
                    else
                    {
                        Logger.LogWarning("EventCsWinPanelMatch: _roundEndMap is null, so don't change");
                    }
                }, TimerFlags.STOP_ON_MAPCHANGE);
            }
            else
            {
                if (IsVoteInProgress && voteEndTimer == null)
                {
                    Logger.LogError("Can't change map after Win/Draw because vote still in Progress");
                    voteEndTimer = AddTimer(1.0f, Handle_VoteEndTimer, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
                }
                else
                {
                    Logger.LogError("Can't change map after Win/Draw because _roundEndMap is null");
                    GGMCDoAutoMapChange(SSMC_ChangeMapTime.ChangeMapTime_Now);
                }
            }
        }
        return HookResult.Continue;
    }
    private void Handle_VoteEndTimer()
    {
        if (!IsVoteInProgress && !MapIsChanging)
        {
            if (voteEndTimer != null)
            {
                try
                {
                    SimpleKillTimer(voteEndTimer);
                }
                catch (System.Exception)
                {
                    Server.NextFrame(() =>
                    {
                        Logger.LogError("Error killing voteEndTimer timer");
                    });
                }
                voteEndTimer = null;
            }

            if (!string.IsNullOrEmpty(_roundEndMap))
            {
                DoMapChange(_roundEndMap, SSMC_ChangeMapTime.ChangeMapTime_Now);
            }
            else
            {
                Logger.LogWarning("Handle_VoteEndTimer: _roundEndMap is null, so don't change");
            }
        }
    }
    private void Timer_ChangeMapOnEmpty()
    {
        Logger.LogInformation("Timer_ChangeMapOnEmpty start");
        if (changeRequested != null)
        {
            changeRequested = null;
        }
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null)
        {
            if (playerEntities.Any())
            {
                Logger.LogInformation("Server is not empty, cancel map change on empty or first start");
                return;
            }
        }
        Logger.LogInformation("Change map on empty server");
        mapChangedOnStart = true;
        GGMCDoAutoMapChange();
    }
    private void TimeLimitTimerHandle()
    {
        _timeLimitTimer = null;
        _timeLimitTimerStarted = false;
        Logger.LogInformation("TimeLimit Timer to start a vote happen.");

        if (canVote)
        {
            if (!roundsManager.MaxRoundsVoted)
            {
                Logger.LogInformation("Time to vote because of TimeLimitTimerHandle");
                if (Config.TimeLimitSettings.VoteNextRoundStartAfterTrigger && TimeLimitExtends < 2) // if TimeLimit Extends 2 times - just start vote
                {
                    if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
                    {
                        // Do not start a map-change timer before we extend to round start/end.
                        TimeLimitChangeMapTimerClear();
                    }
                    _timeLimitVoteRoundStart = true;
                    ExtendTimeLimit(); // Extend time limit to wait the round start or end, but not more than 2 times
                }
                else if (Config.TimeLimitSettings.VoteRoundEndAfterTrigger && TimeLimitExtends < 2)
                {
                    if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
                    {
                        // Do not start a map-change timer before we extend to round start/end.
                        TimeLimitChangeMapTimerClear();
                    }
                    _timeLimitVoteRoundEnd = true;
                    ExtendTimeLimit();
                }
                else
                {
                    if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
                    {
                        TimeLimitChangeMapTimerClear();
                        _timeLimitMapChangeTimer = AddTimer((float)(Config.TimeLimitSettings.TriggerSecondsBeforeEnd - 6), TimeLimitChangeMapTimer, TimerFlags.STOP_ON_MAPCHANGE); // 5 seconds to the map change process plus 1 sec extra
                        Logger.LogInformation($"Start MapChange timer in {Config.TimeLimitSettings.TriggerSecondsBeforeEnd - 6} sec.");
                    }
                    StartVote();
                }
            }
            else
            {
                Logger.LogInformation($"TimeLimit Timer is finished but vote was not started because the vote already done");
                /*                if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
                                {
                                    _timeLimitMapChangeTimer = AddTimer((float)(Config.TimeLimitSettings.TriggerSecondsBeforeEnd + Config.OtherSettings.DelayBeforeChangeSeconds), TimeLimitChangeMapTimer, TimerFlags.STOP_ON_MAPCHANGE);
                                    Logger.LogInformation($"Start MapChange timer in {Config.TimeLimitSettings.TriggerSecondsBeforeEnd + Config.OtherSettings.DelayBeforeChangeSeconds} sec.");
                                } */
            }
        }
        else
        {
            Logger.LogInformation($"TimeLimit Timer is finished but vote was not started because canVote is False and map can't be changed");
            /*            if (Config.TimeLimitSettings.ChangeMapAfterTimeLimit)
                        {
                            lock (_timerLock)
                            {
                                _timeLimitMapChangeTimer = AddTimer((float)(Config.TimeLimitSettings.TriggerSecondsBeforeEnd + Config.OtherSettings.DelayBeforeChangeSeconds), TimeLimitChangeMapTimer, TimerFlags.STOP_ON_MAPCHANGE);
                            }
                            Logger.LogInformation($"Start MapChange timer in {Config.TimeLimitSettings.TriggerSecondsBeforeEnd + Config.OtherSettings.DelayBeforeChangeSeconds} sec.");
                        } */
        }
    }
    private void TimeLimitChangeMapTimerClear()
    {
        if (_timeLimitMapChangeTimer != null)
        {
            try
            {
                SimpleKillTimer(_timeLimitMapChangeTimer);
            }
            catch (System.Exception)
            {
                Server.NextFrame(() =>
                {
                    Logger.LogError("Error killing _timeLimitMapChangeTimer timer");
                });
            }
            _timeLimitMapChangeTimer = null;
        }
    }
    private void TimeLimitChangeMapTimer()
    {
        lock (_timerLock)
        {
            _timeLimitMapChangeTimer = null;
        }
        if (!string.IsNullOrEmpty(_roundEndMap))
        {
            Logger.LogInformation("Change map after Time Limit passed.");
            DoMapChange(_roundEndMap, SSMC_ChangeMapTime.ChangeMapTime_Now);
        }
        else
        {
            Logger.LogError("Can't change map after Time Limit passed, _roundEndMap is null or empty");
        }
    }
    private bool ReloadMapcycle()
    {
        panoramaPreviews = null;
        try
        {
            string jsonString = File.ReadAllText(mapsFilePath);
            if (string.IsNullOrEmpty(jsonString))
            {
                // Log an error or throw an exception, as appropriate for your application
                Logger.LogError("[GGMC] Error: GGMCmaps.json file is empty.");
                return false;
            }
            MapPools.Clear();
            using var doc = JsonDocument.Parse(jsonString);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                Logger.LogError("[GGMC] Error: GGMCmaps.json root element must be an object.");
                return false;
            }
            bool oldFormat = false;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    if (prop.Value.TryGetProperty("ws", out _)
                        || prop.Value.TryGetProperty("mapid", out _)
                        || prop.Value.TryGetProperty("display", out _)
                        || prop.Value.TryGetProperty("minplayers", out _)
                        || prop.Value.TryGetProperty("maxplayers", out _)
                        || prop.Value.TryGetProperty("weight", out _))
                    {
                        oldFormat = true;
                    }
                }
                break;
            }

            if (oldFormat)
            {
                var deserializedDictionary = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, MapInfo>>(jsonString);
                if (deserializedDictionary == null || deserializedDictionary.Count == 0)
                {
                    Logger.LogError("[GGMC] Error: GGMCmaps.json deserialization failed, resulting in null or empty MapList.");
                    return false;
                }
                MapPools["default"] = deserializedDictionary;
                string selectedPool = (!string.IsNullOrEmpty(ActivePoolName) && MapPools.ContainsKey(ActivePoolName))
                    ? ActivePoolName
                    : "default";
                if (!SetActivePool(selectedPool, false, false))
                {
                    Logger.LogError("[GGMC] Error: failed to set active pool from old format.");
                    return false;
                }
            }
            else
            {
                var deserializedPools = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, MapInfo>>>(jsonString);
                if (deserializedPools == null || deserializedPools.Count == 0)
                {
                    Logger.LogError("[GGMC] Error: GGMCmaps.json deserialization failed, resulting in null or empty pool list.");
                    return false;
                }
                foreach (var pool in deserializedPools)
                {
                    if (pool.Value != null && pool.Value.Count > 0)
                    {
                        MapPools[pool.Key] = pool.Value;
                    }
                }
                if (MapPools.Count == 0)
                {
                    Logger.LogError("[GGMC] Error: GGMCmaps.json does not contain any valid pools.");
                    return false;
                }
                string selectedPool = ActivePoolName;
                if (string.IsNullOrEmpty(selectedPool) || !MapPools.ContainsKey(selectedPool))
                {
                    string desiredPool = Config.PoolVoteSettings.DefaultPool;
                    selectedPool = (!string.IsNullOrEmpty(desiredPool) && MapPools.ContainsKey(desiredPool))
                        ? desiredPool
                        : MapPools.Keys.First();
                }
                if (!SetActivePool(selectedPool, false, false))
                {
                    Logger.LogError($"[GGMC] Error: failed to set active pool '{selectedPool}'.");
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogError($"[GGMC] Error reading or deserializing GGMCmaps.json file: {ex.Message}");
            return false;
        }
        return mapstotal > 0;
    }
    internal Uri? GetPanoramaPreview(string mapKey)
    {
        if (panoramaPreviews == null)
        {
            panoramaPreviews = new Dictionary<string, Uri>(StringComparer.Ordinal);
            var filePath = Path.Combine(Path.GetDirectoryName(WebhookNextMapMessagePath)!, "GG1MapPreviews.json");
            try
            {
                using var file = File.OpenRead(filePath);
                var sources = JsonSerializer.Deserialize<Dictionary<string, string?>>(file)
                    ?? throw new JsonException("Expected an object mapping map keys to Panorama resource URIs.");
                foreach (var (key, source) in sources)
                {
                    if (Uri.TryCreate(source, UriKind.Absolute, out var resource) &&
                        resource.Scheme == "s2r" && resource.Host == "panorama" &&
                        resource.AbsolutePath.EndsWith(".vtex", StringComparison.Ordinal) &&
                        string.IsNullOrEmpty(resource.Query) && string.IsNullOrEmpty(resource.Fragment))
                    {
                        panoramaPreviews[key] = resource;
                    }
                    else
                    {
                        Logger.LogWarning("Ignoring invalid Panorama preview URI for map {MapKey} in {Path}.", key, filePath);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                Logger.LogWarning(error, "Using the default Panorama preview. Could not read {Path}.", filePath);
            }
        }

        return panoramaPreviews.GetValueOrDefault(mapKey);
    }

    private bool SetActivePool(string poolName, bool announce, bool clearState)
    {
        if (!MapPools.TryGetValue(poolName, out var pool) || pool.Count == 0)
        {
            Logger.LogError($"[GGMC] Pool '{poolName}' not found or empty.");
            return false;
        }
        ActivePoolName = poolName;
        Maps_from_List = pool;
        BuildDisplayNameToKeyMap(Maps_from_List);
        maplist = Maps_from_List.Keys.ToList();
        mapstotal = maplist.Count;
        if (clearState)
        {
            ClearPoolState();
        }
        if (announce)
        {
            PrintToServerChat("poolvote.changed", poolName);
        }
        return mapstotal > 0;
    }
    private void BuildDisplayNameToKeyMap(Dictionary<string, MapInfo> mapPool)
    {
        DisplayNameToKeyMap.Clear();
        foreach (var mapInfo in mapPool)
        {
            if (!string.IsNullOrEmpty(mapInfo.Value.Display))
            {
                DisplayNameToKeyMap[mapInfo.Value.Display] = mapInfo.Key;
            }
        }
    }
    private void BuildLowPlayerMapIndex()
    {
        LowDisplayNameToKeyMap.Clear();
        if (Config.OtherSettings.LowPlayerMaps == null || Config.OtherSettings.LowPlayerMaps.Count == 0)
        {
            return;
        }
        foreach (var mapInfo in Config.OtherSettings.LowPlayerMaps)
        {
            if (!string.IsNullOrEmpty(mapInfo.Value.Display))
            {
                LowDisplayNameToKeyMap[mapInfo.Value.Display] = mapInfo.Key;
            }
        }
    }
    private bool IsLowPlayerModeActive()
    {
        if (Config.OtherSettings.LowPlayerMaps == null || Config.OtherSettings.LowPlayerMaps.Count == 0)
            return false;
        if (Config.OtherSettings.LowPlayerMaxPlayers <= 0)
            return false;
        int currentPlayers = GetRealClientCount(false);
        return currentPlayers <= Config.OtherSettings.LowPlayerMaxPlayers;
    }
    private void UpdateLowPlayerMode(bool announce)
    {
        bool newMode = IsLowPlayerModeActive();
        if (newMode == _lowPlayerModeActive)
            return;
        _lowPlayerModeActive = newMode;
        if (!announce)
            return;
        int currentPlayers = GetRealClientCount(false);
        int limit = Config.OtherSettings.LowPlayerMaxPlayers;
        if (newMode)
        {
            PrintToServerChat("lowplayers.mode.on", currentPlayers, limit);
        }
        else
        {
            PrintToServerChat("lowplayers.mode.off", currentPlayers, limit);
        }
    }
    private Dictionary<string, MapInfo> GetActiveMapPool()
    {
        return IsLowPlayerModeActive() ? Config.OtherSettings.LowPlayerMaps : Maps_from_List;
    }
    private void AnnounceVotePool()
    {
        if (Config.OtherSettings.LowPlayerMaps == null || Config.OtherSettings.LowPlayerMaps.Count == 0)
            return;
        if (Config.OtherSettings.LowPlayerMaxPlayers <= 0)
            return;
        int currentPlayers = GetRealClientCount(false);
        int limit = Config.OtherSettings.LowPlayerMaxPlayers;
        if (IsLowPlayerModeActive())
        {
            PrintToServerChat("lowplayers.vote.pool", currentPlayers, limit);
        }
        else
        {
            PrintToServerChat("normal.vote.pool", currentPlayers, limit);
        }
    }
    private MenuMode ParseMenuMode(string? modeValue)
    {
        if (string.IsNullOrWhiteSpace(modeValue))
            return MenuMode.Wasd;
        switch (modeValue.Trim().ToLowerInvariant())
        {
            case "wasd":
                return MenuMode.Wasd;
            case "chat":
            case "chatmenu":
                return MenuMode.Chat;
            case "panorama":
                return MenuMode.Panorama;
            case "both":
                Logger.LogWarning("Menu mode 'both' is no longer supported. Falling back to 'wasd'.");
                return MenuMode.Wasd;
            default:
                Logger.LogWarning($"Unknown menu mode '{modeValue}'. Falling back to 'wasd'.");
                return MenuMode.Wasd;
        }
    }
    private MenuMode GetVoteMenuMode()
    {
        return ParseMenuMode(Config.VoteSettings.EndMapVoteMenuMode);
    }
    private MenuMode GetNominationMenuMode()
    {
        return ParseMenuMode(Config.VoteSettings.NominationsMenuMode);
    }
    private MenuMode GetPoolVoteMenuMode()
    {
        return ParseMenuMode(Config.PoolVoteSettings.MenuMode);
    }
    private void ResetMapVoteTimers(bool stopTimers)
    {
        Timer? countdownTimer = voteTimer;
        Timer? resultTimer = voteResultTimer;

        voteTimer = null;
        voteResultTimer = null;

        if (!stopTimers)
            return;

        TryKillMapVoteTimer(countdownTimer, "voteTimer");
        TryKillMapVoteTimer(resultTimer, "voteResultTimer");
    }
    private void TryKillMapVoteTimer(Timer? timer, string timerName)
    {
        if (timer == null)
            return;

        try
        {
            timer.Kill();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, $"Error killing {timerName}");
        }
    }
    private void ClearStaleMapVoteTimers(string source)
    {
        if (voteTimer == null && voteResultTimer == null)
            return;

        Logger.LogWarning($"{source}: Found stale map vote timer state. Clearing it before starting a new vote.");
        ResetMapVoteTimers(true);
    }
    private void BeginMapVote(CCSPlayerController caller, int duration, SSMC_ChangeMapTime changeTime, MenuMode menuMode, string source)
    {
        ClearStaleMapVoteTimers(source);
        IsVoteInProgress = true;
        timeToVote = duration;
        VotesCounter = 0;
        voteTimer = AddTimer(1.0f, EndOfVotes, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        Logger.LogInformation($"Vote Timer started at {source}");
        DoAutoMapVote(caller, duration, changeTime, menuMode);
    }
    //Start vote at the beginning of the round according to rules of Round Manager
    private void StartVote()
    {
        Logger.LogInformation("Vote started according to Round Manager Rules or TimeLimit Timer");
        if (IsPoolVoteInProgress)
        {
            _mapVoteQueued = true;
            Logger.LogInformation("StartVote: Pool vote in progress, queue map vote.");
            return;
        }
        if (IsVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Another vote active when mapvote start. Skip votes");
            return;
        }

        _mapVoteQueued = false;
        roundsManager.MaxRoundsVoted = true;
        BeginMapVote(null!, Config.VoteSettings.VotingTime, SSMC_ChangeMapTime.ChangeMapTime_MapEnd, GetVoteMenuMode(), "StartVote");
    }
    // Автоматическая смена карты на рандомную подходящую
    private void GGMCDoAutoMapChange(SSMC_ChangeMapTime changeTime = SSMC_ChangeMapTime.ChangeMapTime_Now)
    {
        if (!canVote)
        {
            Logger.LogInformation("GGMCDoAutoMapChange: Can't do Auto Map Change - mapcycle is invalid.");
            return;
        }

        if (IsVoteInProgress)
        {
            Logger.LogInformation("GGMCDoAutoMapChange: Can't do Auto Map Change, vote is in progress.");
            return;
        }
        UpdateLowPlayerMode(false);
        var mapPool = GetActiveMapPool();

        //Variables
        string[] validmapnames = new string[512];
        int[] validmapweight = new int[512];
        int validmaps = 0, i = 0;
        int numplayers = GetRealClientCount();
        if (numplayers == 0) numplayers = 1;
        int currentmapweight;
        //  create map list to chose
        foreach (var mapcheck in mapPool)
        {
            if ((mapcheck.Value.MinPlayers != 0 && numplayers < mapcheck.Value.MinPlayers)
                || (mapcheck.Value.MaxPlayers != 0 && numplayers > mapcheck.Value.MaxPlayers)
                || _playedMaps.Contains(mapcheck.Key.ToLower()) || mapcheck.Value.Weight == 0)
            {
                i++;
                continue; //  map does not suite
            }
            //   add map to maplist[i])
            validmaps++;
            validmapnames[validmaps] = mapcheck.Key;
            currentmapweight = mapcheck.Value.Weight == -1 ? Config.OtherSettings.DefaultMapWeight : mapcheck.Value.Weight;
            validmapweight[validmaps] = validmapweight[validmaps - 1] + currentmapweight;
            i++;
        }
        if (validmaps < 1)
        {
            Logger.LogInformation("DoAutoMapChange: Could not automatically change the map, no valid maps available.");
            return;
        }
        int choice = random.Next(1, validmapweight[validmaps]);
        int map = WeightedMap(validmaps, validmapweight, choice);
        if (map == 0)
        {
            Logger.LogInformation($"DoAutoMapChange: Could not automatically change the map, no valid maps available. players {numplayers}, validmaps {validmaps}, validmapweight {validmapweight[validmaps]}, random = {choice} chosen map {map}");
            return;
        }
        /**********************************************************************
                Logger.LogInformation($"validmaps: {validmaps}, validmapweight: {validmapweight[validmaps]}, choice: {choice}, map {map}");
        */
        Logger.LogInformation($"DoAutoMapChange: Changing map to {validmapnames[map]}");
        DoMapChange(validmapnames[map], changeTime);
    }

    //  Команда на смену выбранной карты
    private void DoMapChange(string mapChange, SSMC_ChangeMapTime changeTime = SSMC_ChangeMapTime.ChangeMapTime_Now)
    {
        if (MapIsChanging)
        {
            Logger.LogInformation($"DoMapChange: Map is changing already. Request to change to {mapChange} is cancelled");
            return;
        }
        if (mapChange == "extend.map")
        {
            ExtendMap();
            _roundEndMap = "";
        }
        else
        {
            string mapname = mapChange;
            PrintToServerCenter("mapchange.to", mapname);
            PrintToServerChat("nextmap.info", mapname);
            Console.WriteLine($"Map is changing to {mapname}");
            Logger.LogInformation($"DoMapChange: Map is going to be change to {mapname}");
            MapToChange = mapname;
            if (changeTime == SSMC_ChangeMapTime.ChangeMapTime_Now)
            {
                MapIsChanging = true;
                ChangeMapInFive(mapname);
            }
            else if (changeTime == SSMC_ChangeMapTime.ChangeMapTime_MapEnd)
            {
                if (!Config.VoteSettings.ChangeMapAfterVote)
                {
                    Server.ExecuteCommand($"nextlevel {mapname}");
                    Logger.LogInformation($"Set NextLevel to {mapname}");
                }
                _roundEndMap = mapname;
            }
            else
            {
                Logger.LogError($"Something wrong in DoMapChange - {mapname}");
            }
        }
        Logger.LogInformation("DoMapChange finished");
    }
    /*    private void EmergencyChange()
        {
            Logger.LogInformation($"Emergency Timer to {EmergencyMap}");
            endTimer = null;
            Server.ExecuteCommand($"ds_workshop_changelevel {EmergencyMap}");
        } */
    private void ExtendMap()
    {
        _extendMapCount++;

        PrintToServerCenter("extend.win");
        PrintToServerChat("extend.win");
        var mp_timelimit = ConVar.Find("mp_timelimit");
        if (mp_timelimit != null)
        {
            var timelimitOld = mp_timelimit.GetPrimitiveValue<float>();
            if (timelimitOld > 0)
            {
                TimeLimitValue = timelimitOld + Config.VoteSettings.ExtendMapTimeMinutes;
                Logger.LogInformation($"DoMapChange: Extend Map is winning option. TimeLimit is {timelimitOld}. Time extended by {Config.VoteSettings.ExtendMapTimeMinutes} minutes.");
                mp_timelimit.SetValue(TimeLimitValue);
                Logger.LogInformation($"DoMapChange: TimeLimit now {mp_timelimit.GetPrimitiveValue<float>()}");
                if (Config.TimeLimitSettings.VoteDependsOnTimeLimit)
                {
                    var secondsLeft = (int)TimeLimitValue * 60 - (int)(DateTime.Now - timeLimitStartEventTime).TotalSeconds;
                    float newVoteDelay = secondsLeft - Config.TimeLimitSettings.TriggerSecondsBeforeEnd;
                    if (newVoteDelay <= 0)
                    {
                        Logger.LogError($"ExtendMap: Something wrong with your settings: Map extended on {Config.VoteSettings.ExtendMapTimeMinutes} minutes, New TimeLimit {TimeLimitValue}, Seconds Left to play {secondsLeft}, Trigger Seconds before End {Config.TimeLimitSettings.TriggerSecondsBeforeEnd}");
                    }
                    roundsManager.MaxRoundsVoted = false;
                    Logger.LogInformation($"DoMapChange: Seconds left to play: {secondsLeft}, timer restart for new vote at the end of time limit");
                    StartOrRestartTimeLimitTimer(newVoteDelay);
                    try
                    {
                        SimpleKillTimer(_timeLimitMapChangeTimer);
                    }
                    catch (System.Exception)
                    {
                        Server.NextFrame(() =>
                        {
                            Logger.LogError("Error killing _timeLimitMapChangeTimer timer");
                        });
                    }
                    _timeLimitMapChangeTimer = null;
                }
            }
            else
            {
                Logger.LogError($"DoMapChange: Extend Map is winning option. But time can't be extended because of the cvar mp_timelimit is 0");
            }
        }
        else
        {
            Logger.LogInformation($"DoMapChange: Extend Map is winning option. But time can't be extended because of the problem with the cvar mp_timelimit.");
        }
    }
    private void ChangeMapInFive(string mapname)
    {
        Logger.LogInformation($"Map will be changed in 5 seconds");
        if (Config.OtherSettings.TvStopRecord)
        {
            Server.ExecuteCommand("tv_stoprecord");
            Logger.LogInformation($"tv_stoprecord executed");
        }
        AddTimer(5.0f, () =>
        {
            if (TryGetMapInfo(mapname, out var mapInfo))
            {
                MapToChange = mapname;

                if (mapInfo.WS)
                {
                    if (mapInfo.MapId.Length > 0)
                    {
                        Logger.LogInformation($"Execute command host_workshop_map {mapInfo.MapId}");
                        Server.ExecuteCommand($"host_workshop_map {mapInfo.MapId}");
                    }
                    else
                    {
                        Logger.LogInformation($"Execute command ds_workshop_changelevel {mapname}");
                        Server.ExecuteCommand($"ds_workshop_changelevel {mapname}");
                    }
                }
                else
                {
                    Logger.LogInformation($"Execute command changelevel {mapname}");
                    Server.ExecuteCommand($"changelevel {mapname}");
                }
            }
            else
            {
                Logger.LogError($"DoMapChange: can't find map in list {mapname}");
                MapIsChanging = false;
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }
    private bool TryGetMapInfo(string mapname, [NotNullWhen(true)] out MapInfo? mapInfo)
    {
        if (Maps_from_List.TryGetValue(mapname, out var info) && info != null)
        {
            mapInfo = info;
            return true;
        }
        if (Config.OtherSettings.LowPlayerMaps?.TryGetValue(mapname, out info) == true && info != null)
        {
            mapInfo = info;
            return true;
        }
        mapInfo = null;
        return false;
    }
    private int WeightedMap(int validmaps, int[] validmapweight, int choice)
    {
        for (int i = 1; i <= validmaps; i++)
        {
            if (validmapweight[i] >= choice)
                return i;
        }
        return 0;
    }

    //  Делает меню из карт 
    private ChatMenu CreateMapsMenu(Action<CCSPlayerController, ChatMenuOption> action, CCSPlayerController playerController, bool limits = true, bool useActivePool = false)
    {
        var MapsMenu = new ChatMenu("List of maps:");
        var mapPool = useActivePool ? GetActiveMapPool() : Maps_from_List;

        List<string> selectedMapList = new();
        bool haveSelectedMaps = false;
        if (IsValidPlayer(playerController))
        {
            if (players[playerController.Slot] != null)
            {
                if (players[playerController.Slot].selectedMaps.Count > 0)
                {
                    selectedMapList = players[(int)playerController.Slot].selectedMaps;
                    haveSelectedMaps = true;
                    MapsMenu.AddMenuOption(Localizer["stop.line", selectedMapList.Count], action);
                }
            }
            else
            {
                Logger.LogError($"CreateMapsMenu: Player {playerController.PlayerName} ({playerController.Slot}) is not in players list");
                return null!;
            }
        }
        string[] validmapnames = new string[512];
        string displayName = "";
        int menuSize = 0;
        int numplayers = GetRealClientCount(false);
        bool playersvalid = true;
        if (numplayers == 0) numplayers = 1;
        //  create map list to chose
        foreach (var mapcheck in mapPool)
        {
            bool isInCooldown = Config.VoteSettings.RememberNominatedMaps > 0 && _recentlyNominatedMaps.Contains(mapcheck.Key.ToLower());
            bool isPlayersInvalid = (mapcheck.Value.MinPlayers != 0 && numplayers < mapcheck.Value.MinPlayers) || (mapcheck.Value.MaxPlayers != 0 && numplayers > mapcheck.Value.MaxPlayers);
            bool isPlayed = _playedMaps.Contains(mapcheck.Key.ToLower());
            // Check whether this is the current player's own nomination.
            bool isPlayerNominated = players[playerController.Slot] != null &&
                players[playerController.Slot].ProposedMaps == mapcheck.Key;

            if (isPlayersInvalid || isPlayed)
            {
                playersvalid = false;
            }

            // Skip maps already selected for this menu.
            if (haveSelectedMaps && selectedMapList.Contains(mapcheck.Key))
                continue;

            if (mapcheck.Value.Display.Length > 0)
                displayName = mapcheck.Value.Display;
            else
                displayName = mapcheck.Key;

            // Show maps in cooldown as disabled entries.
            if (isInCooldown)
            {
                MapsMenu.AddMenuOption(displayName + Localizer["map.cooldown"], (p, o) => { }, true); // disabled
                menuSize++;
                continue;
            }

            // Show the player's own nomination as a disabled entry.
            if (limits && isPlayerNominated)
            {
                MapsMenu.AddMenuOption(displayName + Localizer["map.nominated.suffix"], (p, o) => { }, true); // disabled
                menuSize++;
                continue;
            }

            // Skip or mark maps that do not match the active limits.
            if (limits && (!playersvalid || isPlayed))
            {
                playersvalid = true;
                continue;
            }

            // Normal selectable map.
            if (!playersvalid || isPlayed)
            {
                MapsMenu.AddMenuOption(displayName + " (!)", action);
            }
            else
            {
                MapsMenu.AddMenuOption(displayName, action);
            }
            playersvalid = true;
            menuSize++;
        }
        if (menuSize < 1)
        {
            Logger.LogInformation("[GGMC]: Could not create map menu, no valid maps available.");
            return null!;
        }
        //        MapsMenu.PostSelectAction = PostSelectAction.Close;
        return MapsMenu;
    }

    private IWasdMenu CreateMapsMenuWASD(Action<CCSPlayerController, IWasdMenuOption> action, CCSPlayerController playerController, bool freezePlayers = true, bool limits = true, bool useActivePool = false, bool panorama = false)
    {
        IWasdMenu MapsMenu = panorama
            ? wASDMenu.manager.CreatePanoramaMenu("", freezePlayers, showMapPreviews: true)
            : wASDMenu.manager.CreateMenu("", freezePlayers);
        if (MapsMenu is PanoramaMenu display)
        {
            display.TitleText = player => PanoramaText(player, "choose.map");
            if (!limits)
                display.CanSelect = CanChangeMaps;
        }
        var mapPool = useActivePool ? GetActiveMapPool() : Maps_from_List;

        List<string> selectedMapList = new();
        bool haveSelectedMaps = false;
        if (IsValidPlayer(playerController))
        {
            if (players[playerController.Slot] != null)
            {
                if (players[playerController.Slot].selectedMaps.Count > 0)
                {
                    selectedMapList = players[(int)playerController.Slot].selectedMaps;
                    haveSelectedMaps = true;
                    using (new WithTemporaryCulture(playerController.GetLanguage()))
                    {
                        MapsMenu.Add(_localizer["stop.line", selectedMapList.Count], action, Panorama.Enabled && panorama ? "ggmc.stop" : null);
                    }
                }
            }
            else
            {
                Logger.LogError($"CreateMapsMenu: Player {playerController.PlayerName} ({playerController.Slot}) is not in players list");
                return null!;
            }
        }
        string[] validmapnames = new string[512];
        string displayName = "";
        int menuSize = 0;
        int numplayers = GetRealClientCount(false);
        bool playersvalid = true;
        if (numplayers == 0) numplayers = 1;

        //  create map list to chose
        foreach (var mapcheck in mapPool)
        {
            bool isInCooldown = Config.VoteSettings.RememberNominatedMaps > 0 && _recentlyNominatedMaps.Contains(mapcheck.Key.ToLower());
            bool isPlayersInvalid = (mapcheck.Value.MinPlayers != 0 && numplayers < mapcheck.Value.MinPlayers) || (mapcheck.Value.MaxPlayers != 0 && numplayers > mapcheck.Value.MaxPlayers);
            bool isPlayed = _playedMaps.Contains(mapcheck.Key.ToLower());
            // Check whether this is the current player's own nomination.
            bool isPlayerNominated = players[playerController.Slot] != null &&
                players[playerController.Slot].ProposedMaps == mapcheck.Key;

            if (isPlayersInvalid || isPlayed)
            {
                playersvalid = false;
            }

            // Skip maps already selected for this menu.
            if (haveSelectedMaps && selectedMapList.Contains(mapcheck.Key))
                continue;

            if (!string.IsNullOrEmpty(mapcheck.Value.Display))
                displayName = mapcheck.Value.Display;
            else
                displayName = mapcheck.Key;

            string? previewKey = panorama ? mapcheck.Key : null;

            // Show maps in cooldown as disabled entries.
            if (isInCooldown)
            {
                using (new WithTemporaryCulture(playerController.GetLanguage()))
                {
                    MapsMenu.Add(displayName + _localizer["map.cooldown"], (p, o) => { }, previewKey,
                        Panorama.Enabled && panorama ? DisableOption.DisableShowNumber : DisableOption.None); // Disabled no-op entry.
                }
                menuSize++;
                playersvalid = true;
                continue;
            }

            // Show the player's own nomination as a disabled entry.
            if (limits && isPlayerNominated)
            {
                using (new WithTemporaryCulture(playerController.GetLanguage()))
                {
                    MapsMenu.Add(displayName + _localizer["map.nominated.suffix"], (p, o) => { }, previewKey,
                        Panorama.Enabled && panorama ? DisableOption.DisableShowNumber : DisableOption.None); // Disabled no-op entry.
                }
                menuSize++;
                playersvalid = true;
                continue;
            }

            // Skip or mark maps that do not match the active limits.
            if (limits && (!playersvalid || isPlayed))
            {
                playersvalid = true;
                continue;
            }

            // Normal selectable map.
            if (!playersvalid || isPlayed)
            {
                MapsMenu.Add(displayName + " (!)", action, previewKey);
            }
            else
            {
                MapsMenu.Add(displayName, action, previewKey);
            }
            playersvalid = true;
            menuSize++;
        }

        if (menuSize < 1)
        {
            Logger.LogInformation("[GGMC]: Could not create map menu, no valid maps available.");
            return null!;
        }
        return MapsMenu;
    }

    // Админ выбирает ручной выбор карты для смены или автоматический
    private void AdminChangeMapHandle(CCSPlayerController caller, IWasdMenuOption option)
    {
        if (IsValidPlayer(caller))
        {

            IWasdMenu? acm_menu;
            using (new WithTemporaryCulture(caller.GetLanguage()))
            {
                acm_menu = wASDMenu.manager.CreateMenu(_localizer["choose.map"], Config.MenuSettings.FreezeAdminInMenu);
                acm_menu.Add(_localizer["manual.map"], AdminChangeMapManual); // Simply change the map
                acm_menu.Add(_localizer["automatic.map"], AdminChangeMapAuto); // Start voting for map
            }
            acm_menu.Prev = option.Parent?.Options?.Find(option);
            wASDMenu.manager.OpenSubMenu(caller, acm_menu);
        }
    }
    //  Админ выбрал ручной выбор для смены, выбор карты и смена
    private void AdminChangeMapManual(CCSPlayerController player, IWasdMenuOption option)
    {
        if (IsValidPlayer(player))
        {
            bool panorama = AdminPanorama(Config.MenuSettings.AdminChangeMapMenuMode);
            bool submenu = panorama && Panorama.IsBuiltInOpen(player);
            if (!submenu)
                wASDMenu.manager.CloseMenu(player);
            var acmm_menu = CreateMapsMenuWASD(Handle_AdminManualChange, player, Config.MenuSettings.FreezeAdminInMenu, false,
                panorama: panorama);
            if (acmm_menu == null)
                return;
            if (submenu)
            {
                acmm_menu.Prev = option.Parent?.Options?.Find(option);
                wASDMenu.manager.OpenSubMenu(player, acmm_menu);
            }
            else
                wASDMenu.manager.OpenMainMenu(player, acmm_menu);
        }
        return;
    }
    //  Карта выбрана - меняем    
    private void Handle_AdminManualChange(CCSPlayerController player, IWasdMenuOption option)
    {
        if (option == null || option.OptionDisplay == null)
        {
            Logger.LogInformation("[GGMC]: Admin " + player.PlayerName + " has chosen map for manual change but option is null.");
            wASDMenu.manager.CloseMenu(player);
            return;
        }
        string map = MenuMapKey(player, option);

        Logger.LogInformation($"[GGMC]: Admin {player.PlayerName} has chosen map {map} for manual change.");
        wASDMenu.manager.CloseMenu(player);
        DoMapChange(map, SSMC_ChangeMapTime.ChangeMapTime_Now);
    }
    //  Админ выбрал автоматический выбор для смены, отсылка на GGMCDoAutoMapChange, которая с этим справляется
    private void AdminChangeMapAuto(CCSPlayerController player, IWasdMenuOption option)
    {
        Logger.LogInformation("[GGMC]: Admin " + player.PlayerName + " has chosen auto map change.");
        wASDMenu.manager.CloseMenu(player);
        GGMCDoAutoMapChange(SSMC_ChangeMapTime.ChangeMapTime_Now);
    }
    //  Админ запускает общее голосования за выбор карты - выбор карт для голосования ручной или автоматом
    private void AdminStartVotesMapHandle(CCSPlayerController caller, IWasdMenuOption option)
    {
        if (IsValidPlayer(caller))
        {
            Logger.LogInformation($"[GGMC]: Admin {caller.PlayerName} want to start vote for map.");

            IWasdMenu? acvm_menu;
            using (new WithTemporaryCulture(caller.GetLanguage()))
            {
                acvm_menu = wASDMenu.manager.CreateMenu(_localizer["choose.map"]);
                acvm_menu.Add(_localizer["manual.map"], AdminVoteMapManual); // Simply change the map
                acvm_menu.Add(_localizer["automatic.map"], AdminVoteMapAuto); // Start voting for map
            }
            acvm_menu.Prev = option.Parent?.Options?.Find(option);
            wASDMenu.manager.OpenSubMenu(caller, acvm_menu);
        }
    }
    //  Админ выбрал ручной выбор карт    
    private void AdminVoteMapManual(CCSPlayerController player, IWasdMenuOption option)
    {
        if (IsValidPlayer(player))
        {
            bool panorama = AdminPanorama(Config.MenuSettings.AdminManualMapVoteMenuMode);
            bool submenu = panorama && Panorama.IsBuiltInOpen(player);
            if (!submenu)
                wASDMenu.manager.CloseMenu(player);
            var avmm_menu = CreateMapsMenuWASD(Handle_VoteMapManual, player, Config.MenuSettings.FreezeAdminInMenu, false,
                panorama: panorama);
            if (avmm_menu == null)
                return;
            if (submenu)
            {
                avmm_menu.Prev = option.Parent?.Options?.Find(option);
                wASDMenu.manager.OpenSubMenu(player, avmm_menu);
            }
            else
                wASDMenu.manager.OpenMainMenu(player, avmm_menu);
        }
        return;
    }
    //  Обработка процесса, пока админ набирает карты. Когда готово - запуск голосования
    private void Handle_VoteMapManual(CCSPlayerController caller, IWasdMenuOption option)
    {
        if (IsValidPlayer(caller) && option != null && option.OptionDisplay != null)
        {
            string stopline = Localizer["stop.line", players[caller.Slot].selectedMaps.Count];
            string fromMenu = option.OptionDisplay;

            bool stop = Panorama.IsBuiltInOpen(caller) && option.Key != null
                ? option.Key == "ggmc.stop" : fromMenu == stopline;
            if (stop)
            {
                wASDMenu.manager.CloseMenu(caller);
                if (IsVoteInProgress)
                {
                    caller.PrintToChat(Localizer["vote.inprogress"]);
                }
                else
                {
                    DoManualMapVote(caller);
                }
            }
            else
            {
                players[caller.Slot].selectedMaps.Add(MenuMapKey(caller, option));
                if (players[caller.Slot].selectedMaps.Count == Config.VoteSettings.MapsInVote)
                {
                    wASDMenu.manager.CloseMenu(caller);
                    DoManualMapVote(caller);
                }
                else
                {
                    if (Panorama.IsBuiltInOpen(caller))
                    {
                        var updated = CreateMapsMenuWASD(Handle_VoteMapManual, caller,
                            Config.MenuSettings.FreezeAdminInMenu, false, panorama: true);
                        if (updated != null)
                            Panorama.ReplaceBuiltInPage(caller, updated);
                    }
                    else
                    {
                        AdminVoteMapManual(caller, null!);
                    }
                }
            }
        }
    }
    //  В итоге Запуск голосования по вручную набранным картам
    private void DoManualMapVote(CCSPlayerController caller)
    {
        if (IsValidPlayer(caller))
        {
            if (players[caller.Slot].selectedMaps.Count < 2)
            {
                caller.PrintToChat(Localizer["vote.notenough"]);
            }
            if (IsPoolVoteInProgress)
            {
                PrintToPlayerChat(caller, "poolvote.inprogress");
            }
            else if (IsVoteInProgress)
            {
                caller.PrintToChat(Localizer["vote.inprogress"]);
            }
            else
            {
                Logger.LogInformation($"[GGMC]: Admin {caller.PlayerName} starts vote.");
                IsVoteInProgress = true;
                DoAutoMapVote(caller, Config.VoteSettings.VotingTime, SSMC_ChangeMapTime.ChangeMapTime_Now, GetVoteMenuMode());
            }
        }
    }
    private void AdminVoteMapAuto(CCSPlayerController player, IWasdMenuOption option)
    {
        wASDMenu.manager.CloseMenu(player);
        Logger.LogInformation($"[GGMC]: Admin {player.PlayerName} started vote auto.");
        if (IsPoolVoteInProgress)
        {
            Logger.LogInformation($"AdminVoteMapAuto: Pool vote in progress, skip votes.");
            if (IsValidPlayer(player))
            {
                PrintToPlayerChat(player, "poolvote.inprogress");
            }
            return;
        }
        if (IsVoteInProgress)
        {
            Logger.LogInformation($"AdminVoteMapAuto: Another vote active when admin {player.PlayerName} started votes. Skip votes");
            if (IsValidPlayer(player))
            {
                player.PrintToChat(Localizer["vote.inprogress"]);
            }
            return;
        }

        BeginMapVote(null!, Config.VoteSettings.VotingTime, SSMC_ChangeMapTime.ChangeMapTime_Now, GetVoteMenuMode(), "AdminVoteMapAuto");
    }
    //  Старт голосования "менять карту или нет"
    private void VotesForChangeMapHandle(CCSPlayerController caller, IWasdMenuOption option)
    {
        if (IsValidPlayer(caller))
        {
            wASDMenu.manager.CloseMenu(caller);
            if (IsVoteInProgress || IsPoolVoteInProgress)
            {
                using (new WithTemporaryCulture(caller.GetLanguage()))
                {
                    caller.PrintToChat(_localizer["vote.inprogress"]);
                }
                return;
            }
            Logger.LogInformation($"[GGMC]: Admin {caller.PlayerName} started vote to change map or not.");
            if (GlobalWASDMenu != null)
            {
                Logger.LogError($"GlobalWASDMenu is not null but should be, possibly another vote is active");
                return;
            }
            if (GlobalChatMenu != null)
            {
                Logger.LogError($"GlobalChatMenu is not null but should be, possibly another vote is active");
                return;
            }
            IsVoteInProgress = true;
            optionCounts.Clear();
            votePlayers.Clear();

            if (Panorama.Enabled
                ? Config.VoteSettings.YesNoCS2NativeVote ?? Config.VoteSettings.YesNoVotePanorama
                : Config.VoteSettings.YesNoVotePanorama)
            {
                var voteMenu = new PanoramaVote(this);
                voteMenu.StartVote(Config.VoteSettings.VotingTime, Config.VoteSettings.PanoramaSFUIString, "vote.changeornot.panorama", HandlerPanoramaVotesChangeOrNot, HandlerPanoramaVoteResult);
                return;
            }

            var menuMode = Panorama.Enabled ? MenuMode.Chat : GetVoteMenuMode();
            bool useWasd = menuMode != MenuMode.Chat;
            bool useChat = menuMode == MenuMode.Chat;

            if (useWasd)
            {
                GlobalWASDMenu = wASDMenu.manager.CreateMenu(_localizer["vote.changeornot"], Config.MenuSettings.FreezePlayerInMenu, true);
                if (GlobalWASDMenu == null)
                {
                    Logger.LogError($"GlobalWASDMenu is null but should not be, something is wrong");
                    IsVoteInProgress = false;
                    return;
                }
                GlobalWASDMenu.Add(_localizer["vote.yes"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot))
                    {
                        option.Count++;
                        wASDMenu.UpdatePlayersCenterHtml();
                        votePlayers.Add(player.Slot, "Yes");
                        if (!optionCounts.TryGetValue("Yes", out int count))
                            optionCounts["Yes"] = 1;
                        else
                            optionCounts["Yes"] = count + 1;
                        if (Config.OtherSettings.PrintPlayersChoiceInChat)
                        {
                            PrintToServerChat("player.voteforchange", player.PlayerName);
                        }
                        else
                        {
                            PrintToPlayerChat(player, "player.voteforchange", player.PlayerName);
                        }
                    }
                    wASDMenu.manager.CloseMenu(player);
                    if (useChat)
                        MenuManager.CloseActiveMenu(player);
                }, "Yes");
                GlobalWASDMenu.Add(_localizer["vote.no"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot))
                    {
                        option.Count++;
                        wASDMenu.UpdatePlayersCenterHtml();
                        votePlayers.Add(player.Slot, "No");
                        if (!optionCounts.TryGetValue("No", out int count))
                            optionCounts["No"] = 1;
                        else
                            optionCounts["No"] = count + 1;
                        if (Config.OtherSettings.PrintPlayersChoiceInChat)
                        {
                            PrintToServerChat("player.voteagainstchange", player.PlayerName);
                        }
                        else
                        {
                            PrintToPlayerChat(player, "player.voteagainstchange", player.PlayerName);
                        }
                    }
                    wASDMenu.manager.CloseMenu(player);
                    if (useChat)
                        MenuManager.CloseActiveMenu(player);
                }, "No");
            }
            if (useChat)
            {
                GlobalChatMenu = new ChatMenu(_localizer["vote.changeornot"]);
                if (GlobalChatMenu == null)
                {
                    Logger.LogError($"GlobalChatMenu is null but should not be, something is wrong");
                    IsVoteInProgress = false;
                    return;
                }
                GlobalChatMenu.AddMenuOption(_localizer["vote.yes"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot))
                    {
                        votePlayers.Add(player.Slot, "Yes");
                        if (!optionCounts.TryGetValue("Yes", out int count))
                            optionCounts["Yes"] = 1;
                        else
                            optionCounts["Yes"] = count + 1;
                        if (Config.OtherSettings.PrintPlayersChoiceInChat)
                        {
                            PrintToServerChat("player.voteforchange", player.PlayerName);
                        }
                        else
                        {
                            PrintToPlayerChat(player, "player.voteforchange", player.PlayerName);
                        }
                    }
                    MenuManager.CloseActiveMenu(player);
                    if (useWasd)
                        wASDMenu.manager.CloseMenu(player);
                });
                GlobalChatMenu.AddMenuOption(_localizer["vote.no"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot))
                    {
                        votePlayers.Add(player.Slot, "No");
                        if (!optionCounts.TryGetValue("No", out int count))
                            optionCounts["No"] = 1;
                        else
                            optionCounts["No"] = count + 1;
                        if (Config.OtherSettings.PrintPlayersChoiceInChat)
                        {
                            PrintToServerChat("player.voteagainstchange", player.PlayerName);
                        }
                        else
                        {
                            PrintToPlayerChat(player, "player.voteagainstchange", player.PlayerName);
                        }
                    }
                    MenuManager.CloseActiveMenu(player);
                    if (useWasd)
                        wASDMenu.manager.CloseMenu(player);
                });
            }

            var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
            if (playerEntities != null && playerEntities.Any())
            {
                foreach (var player in playerEntities)
                {
                    if (!Config.VoteSettings.SpectatorsCanVote && player.Team == CsTeam.Spectator)
                        continue;
                    if (useChat && GlobalChatMenu != null)
                        MenuManager.OpenChatMenu(player, GlobalChatMenu);
                    if (useWasd && GlobalWASDMenu != null)
                        wASDMenu.manager.OpenMainMenu(player, GlobalWASDMenu);
                }

                AddTimer((float)Config.VoteSettings.VotingTime, () => TimerChangeOrNot(), TimerFlags.STOP_ON_MAPCHANGE);
            }
            else
            {
                Logger.LogError("VotesForChangeMapHandle: No valid players found to open menu for.");
                IsVoteInProgress = false;
            }
        }
    }
    private void HandlerPanoramaVotesChangeOrNot(PanoramaVoteAction action, int param1, int param2)
    {
        switch (action)
        {
            case PanoramaVoteAction.VoteAction_Start: // On Vote Start
                {
                    Logger.LogInformation("PanoramaVote: Change map or not vote started.");
                    break;
                }
            case PanoramaVoteAction.VoteAction_Vote: // On Player Vote: param1 = client slot, param2 = choice (VOTE_OPTION1=yes, VOTE_OPTION2=no)
                {
                    CCSPlayerController player = Utilities.GetPlayerFromSlot(param1)!;
                    if (player == null || !player.IsValid || player.Connected != PlayerConnectedState.Connected)
                    {
                        break;
                    }

                    string choice;
                    string chatMessage;
                    if (param2 == (int)VoteOptions.YES)
                    {
                        choice = "Yes";
                        chatMessage = "player.voteforchange";
                    }
                    else if (param2 == (int)VoteOptions.NO)
                    {
                        choice = "No";
                        chatMessage = "player.voteagainstchange";
                    }
                    else
                    {
                        break;
                    }

                    votePlayers.Add(player.Slot, choice);
                    if (!optionCounts.TryGetValue(choice, out int count))
                        optionCounts[choice] = 1;
                    else
                        optionCounts[choice] = count + 1;
                    if (Config.OtherSettings.PrintPlayersChoiceInChat)
                    {
                        PrintToServerChat(chatMessage, player.PlayerName);
                    }
                    else
                    {
                        PrintToPlayerChat(player, chatMessage, player.PlayerName);
                    }
                    break;
                }
            case PanoramaVoteAction.VoteAction_End:
                {
                    if ((PanoramaVoteEndReason)param1 == PanoramaVoteEndReason.VoteEnd_Cancelled) // Vote Cancelled
                    {
                        Logger.LogInformation("PanoramaVote: Vote ended because it was cancelled.");
                    }
                    else if ((PanoramaVoteEndReason)param1 == PanoramaVoteEndReason.VoteEnd_AllVotes) // Everyone Voted
                    {
                        Logger.LogInformation("PanoramaVote: Vote ended because everyone voted.");
                    }
                    else if ((PanoramaVoteEndReason)param1 == PanoramaVoteEndReason.VoteEnd_TimeUp) // Time is up
                    {
                        Logger.LogInformation("PanoramaVote: Vote ended because time expired.");
                    }

                    break;
                }
        }
    }
    private bool HandlerPanoramaVoteResult(PanoramaVoteInfo info)
    {
        IsVoteInProgress = false;
        GlobalChatMenu = null;
        GlobalWASDMenu = null;
        //        string result;
        if (info.yes_votes > info.num_clients * Config.VoteSettings.VotesToWin)
        {
            //            result = "voted.forchange";
            return true;
        }
        else
        {
            //            result = "voted.againstchange";
            return false;
        }
        //        PrintToServerCenter(result);
        //        PrintToServerChat(result);
    }
    private void AdminSetNextMapHandle(CCSPlayerController player, IWasdMenuOption option)
    {
        if (IsValidPlayer(player))
        {
            bool panorama = AdminPanorama(Config.MenuSettings.AdminSetNextMapMenuMode);
            bool submenu = panorama && Panorama.IsBuiltInOpen(player);
            if (!submenu)
                wASDMenu.manager.CloseMenu(player);
            var acmm_menu = CreateMapsMenuWASD(Handle_AdminSetNextMap, player, Config.MenuSettings.FreezeAdminInMenu, false,
                panorama: panorama);
            if (acmm_menu == null)
                return;
            if (submenu)
            {
                acmm_menu.Prev = option.Parent?.Options?.Find(option);
                wASDMenu.manager.OpenSubMenu(player, acmm_menu);
            }
            else
                wASDMenu.manager.OpenMainMenu(player, acmm_menu);
        }
        return;
    }
    private void AdminPoolSwitchHandle(CCSPlayerController caller, IWasdMenuOption option)
    {
        if (!IsValidPlayer(caller))
            return;
        if (MapPools.Count == 0)
        {
            PrintToPlayerChat(caller, "poolvote.notenoughpools");
            return;
        }
        IWasdMenu? poolMenu;
        using (new WithTemporaryCulture(caller.GetLanguage()))
        {
            poolMenu = wASDMenu.manager.CreateMenu(_localizer["pool.switch.title"], Config.MenuSettings.FreezeAdminInMenu);
        }
        foreach (var pool in MapPools.Keys)
        {
            string poolName = pool;
            poolMenu.Add(poolName, Handle_AdminPoolSwitch);
        }
        poolMenu.Prev = option.Parent?.Options?.Find(option);
        wASDMenu.manager.OpenSubMenu(caller, poolMenu);
    }
    private void Handle_AdminPoolSwitch(CCSPlayerController player, IWasdMenuOption option)
    {
        if (!IsValidPlayer(player) || option == null || option.OptionDisplay == null)
            return;
        if (IsPoolVoteInProgress)
        {
            PrintToPlayerChat(player, "poolvote.inprogress");
            return;
        }
        if (IsVoteInProgress)
        {
            PrintToPlayerChat(player, "vote.inprogress");
            return;
        }
        string poolName = option.OptionDisplay;
        wASDMenu.manager.CloseMenu(player);
        if (SetActivePool(poolName, true, true))
            return;
        PrintToPlayerChat(player, "poolvote.notenoughpools");
    }
    private void AdminPoolVoteHandle(CCSPlayerController caller, IWasdMenuOption option)
    {
        if (!IsValidPlayer(caller))
            return;
        if (IsPoolVoteInProgress)
        {
            PrintToPlayerChat(caller, "poolvote.inprogress");
            return;
        }
        if (IsVoteInProgress)
        {
            PrintToPlayerChat(caller, "vote.inprogress");
            return;
        }
        if (!IsPoolVoteAllowed(out string reasonKey))
        {
            if (!string.IsNullOrEmpty(reasonKey))
                PrintToPlayerChat(caller, reasonKey);
            return;
        }
        Logger.LogInformation($"[GGMC]: Admin {caller.PlayerName} started pool vote.");
        IsPoolVoteInProgress = true;
        CleanPoolVoteArrays();
        MakePoolVoteTimer(Config.PoolVoteSettings.IntervalBetweenVotes);
        StartPoolVoteMenu();
    }
    private void Handle_AdminSetNextMap(CCSPlayerController player, IWasdMenuOption option)
    {
        if (option == null || option.OptionDisplay == null)
        {
            Logger.LogInformation("[GGMC]: Admin " + player.PlayerName + " has chosen null map to set as nextmap.");
            wASDMenu.manager.CloseMenu(player);
            return;
        }
        string map = MenuMapKey(player, option);

        Logger.LogInformation($"[GGMC]: Admin {player.PlayerName} has chosen map {map} to set as nextmap.");
        wASDMenu.manager.CloseMenu(player);
        DoMapChange(map, SSMC_ChangeMapTime.ChangeMapTime_MapEnd);
    }
    private void TimerChangeOrNot()
    {
        if (GlobalWASDMenu != null)
        {
            var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
            if (playerEntities != null && playerEntities.Any())
            {
                foreach (var player in playerEntities)
                {
                    wASDMenu.manager.CloseActiveMenu(GlobalWASDMenu);
                }
            }
        }
        IsVoteInProgress = false;
        GlobalChatMenu = null;
        GlobalWASDMenu = null;
        if (optionCounts.Count == 0)
        {
            PrintToServerCenter("vote.failed");
            return;
        }
        string result;
        if (optionCounts.Aggregate((x, y) => x.Value > y.Value ? x : y).Key == "Yes")
        {
            result = "voted.forchange";
        }
        else
        {
            result = "voted.againstchange";
        }
        PrintToServerCenter(result);
        PrintToServerChat(result);
    }
    //  Автоматически набираются карты для голосования или используются набранные админом и запускается общее голосование
    private void DoAutoMapVote(CCSPlayerController caller, int timeToMapVote = 20, SSMC_ChangeMapTime changeTime = SSMC_ChangeMapTime.ChangeMapTime_Now, MenuMode menuMode = MenuMode.Wasd)
    {
        string mapNameKey;
        if (!canVote)
        {
            Console.WriteLine("[GGMC] Can't vote now");
            Server.NextFrame(() =>
            {
                Logger.LogInformation("DoAutoMapVote: Can't do Auto Map Vote - not canVote.");
            });
            IsVoteInProgress = false;
            if (voteTimer != null)
            {
                try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                voteTimer = null;
            }
            return;
        }
        if (GlobalWASDMenu != null)
        {
            Logger.LogError($"GlobalWASDMenu is not null but should be, possibly another vote is active");
            IsVoteInProgress = false;
            if (voteTimer != null)
            {
                try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                voteTimer = null;
            }
            return;
        }
        if (GlobalChatMenu != null)
        {
            Logger.LogError($"GlobalChatMenu is not null but should be, possibly another vote is active");
            IsVoteInProgress = false;
            if (voteTimer != null)
            {
                try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                voteTimer = null;
            }
            return;
        }
        int ConfigMapsInVote = 0;
        optionCounts.Clear();
        votePlayers.Clear();
        UpdateLowPlayerMode(false);
        AnnounceVotePool();
        var mapPool = GetActiveMapPool();
        bool useWasd = menuMode != MenuMode.Chat;
        bool useChat = menuMode == MenuMode.Chat;
        if (useChat)
        {
            if (Config.VoteSettings.MapsInVote < 6)
            {
                ConfigMapsInVote = Config.VoteSettings.MapsInVote;
            }
            else
            {
                ConfigMapsInVote = 5;
                Logger.LogWarning("Maps in Vote set to 5 because this is the maximum for ChatMenu");
            }
            GlobalChatMenu = new ChatMenu(_localizer["choose.map"]);
            if (GlobalChatMenu == null)
            {
                Logger.LogError($"GlobalChatMenu is null but should not be, something is wrong");
                IsVoteInProgress = false;
                if (voteTimer != null)
                {
                    try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                    voteTimer = null;
                }
                return;
            }
        }
        if (useWasd)
        {
            if (!useChat)
            {
                ConfigMapsInVote = Config.VoteSettings.MapsInVote;
            }
            GlobalWASDMenu = menuMode == MenuMode.Panorama
                ? wASDMenu.manager.CreatePanoramaMenu("", Config.MenuSettings.FreezePlayerInMenu, Config.MenuSettings.DisplayVotesCount, showMapPreviews: true)
                : wASDMenu.manager.CreateMenu("", Config.MenuSettings.FreezePlayerInMenu, Config.MenuSettings.DisplayVotesCount);
            if (GlobalWASDMenu == null)
            {
                Logger.LogError($"GlobalWASDMenu is null but should not be, something is wrong");
                IsVoteInProgress = false;
                if (voteTimer != null)
                {
                    try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                    voteTimer = null;
                }
                return;
            }
        }
        if (Panorama.Enabled && GlobalWASDMenu is PanoramaMenu panorama)
        {
            var deadline = Server.CurrentTime + timeToMapVote;
            panorama.TitleText = player => PanoramaText(player, "choose.map");
            panorama.ItemText = (player, option) => option.Key is "extend.map" or "novote.line"
                ? PanoramaText(player, option.Key) : option.OptionDisplay ?? "";
            panorama.SecondsRemaining = () => Math.Max(0, (int)Math.Ceiling(deadline - Server.CurrentTime));
        }
        mapsToVote.Clear();
        int mapsinvote = 0, i = 0;

        // If called by admin, he has selected maps to vote
        if (IsValidPlayer(caller) && players[caller.Slot].selectedMaps.Count > 1)
        {
            foreach (var mapName in players[caller.Slot].selectedMaps)
            {
                if (mapPool.ContainsKey(mapName))
                {
                    mapsToVote.Add(mapName);
                    if (++mapsinvote == ConfigMapsInVote) break;
                }
            }
        }
        else // otherwise we select random maps
        {
            if (nominatedMaps.Count > 0)
            {
                foreach (var mapName in nominatedMaps)
                {
                    if (mapPool.ContainsKey(mapName))
                    {
                        mapsToVote.Add(mapName);
                        if (++mapsinvote == ConfigMapsInVote) break;
                    }
                }
                //                mapsToVoteStr = string.Join(", ", mapsToVote);
                //                Logger.LogInformation($"mapsinvote: {mapsinvote}, Nominated mapsToVoteStr: {mapsToVoteStr}");
            }
            if (mapsinvote < ConfigMapsInVote)
            {
                string[] validmapnames = new string[512];
                int[] validmapweight = new int[512];
                validmapweight[0] = 0;
                int validmaps = 0;
                int numplayers = GetRealClientCount(false);
                int currentmapweight;
                if (numplayers == 0) numplayers = 1;
                //  create map list to chose
                foreach (var mapcheck in mapPool)
                {
                    if ((mapcheck.Value.MinPlayers != 0 && numplayers < mapcheck.Value.MinPlayers)
                        || (mapcheck.Value.MaxPlayers != 0 && numplayers > mapcheck.Value.MaxPlayers)
                        || _playedMaps.Contains(mapcheck.Key.ToLower())
                        || (mapsToVote.Count > 0 && mapsToVote.Contains(mapcheck.Key))
                        || mapcheck.Value.Weight == 0)
                    {
                        continue; //  map does not suite
                    }
                    //   add map to maplist[i])
                    validmaps++;
                    validmapnames[validmaps] = mapcheck.Key;
                    currentmapweight = mapcheck.Value.Weight == -1 ? Config.OtherSettings.DefaultMapWeight : mapcheck.Value.Weight;
                    if (currentmapweight < 1)
                    {
                        Logger.LogInformation($"Update weight for {mapcheck.Key} from {currentmapweight} to default");
                        currentmapweight = Config.OtherSettings.DefaultMapWeight;
                    }
                    validmapweight[validmaps] = validmapweight[validmaps - 1] + currentmapweight;
                }
                if (validmaps < 1 && mapsinvote == 0)
                {
                    Logger.LogInformation("DoAutoMapVote: Could not run automatic vote, no nominated and valid maps available.");
                    IsVoteInProgress = false;
                    if (voteTimer != null)
                    {
                        try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                        voteTimer = null;
                    }
                    return;
                }

                int mapstochose = ConfigMapsInVote - mapsinvote;
                if (mapstochose > validmaps)
                {
                    Logger.LogWarning($"Number of valid maps ({validmaps}) is less than maps to choose. Only {validmaps} will be selected");
                    mapstochose = validmaps;
                }
                if (mapstochose > 0)
                {
                    int choice, map;
                    List<int> selectedIndices = new List<int>();
                    i = 0;
                    int maxweight = 1;
                    for (i = 0; i < mapstochose; i++)
                    {
                        if (validmapweight[validmaps] < validmaps)
                        {
                            maxweight = validmaps;
                            Logger.LogError($"Fix maxweight from {validmapweight[validmaps]} to {maxweight}");
                        }
                        else
                        {
                            maxweight = validmapweight[validmaps];
                        }
                        choice = random.Next(1, maxweight);
                        map = WeightedMap(validmaps, validmapweight, choice);
                        if (map < 1)
                        {
                            Logger.LogError($"Cannot choose map. players {numplayers}, validmaps {validmaps}. Something wrong with map weights");
                            break;
                        }
                        // Ensure unique map selection
                        if (selectedIndices.Contains(map))
                        {
                            int originalMap = map;
                            bool foundUnique = false;
                            for (int offset = 1; offset < validmaps && !foundUnique; offset++)
                            {
                                int up = map + offset;
                                int down = map - offset;
                                if (up <= validmaps && !selectedIndices.Contains(up))
                                {
                                    map = up;
                                    foundUnique = true;
                                }
                                else if (down > 0 && !selectedIndices.Contains(down))
                                {
                                    map = down;
                                    foundUnique = true;
                                }
                            }

                            if (!foundUnique)
                            {
                                Logger.LogError($"Cannot choose unique map. Players: {numplayers}, valid maps: {validmaps}, original choice: {originalMap}");
                                continue;
                            }
                        }

                        //                        if (mapsToVote.Contains(validmapnames[map]))
                        //                            continue;
                        selectedIndices.Add(map);
                        mapsToVote.Add(validmapnames[map]);
                        mapsinvote++;
                        // Convert selectedIndices to a string
                        //                        string selectedIndicesStr = string.Join(", ", selectedIndices);

                        // Convert mapsToVote to a string
                        //                        string mapsToVoteStr = string.Join(", ", mapsToVote);

                        // Log the arrays
                        //                        Logger.LogInformation($"Selected Indices: {selectedIndicesStr}");
                        //                        Logger.LogInformation($"Maps to Vote: {mapsToVoteStr}");
                    }
                }
            }
        }
        if (mapsinvote == 0)
        {
            Console.WriteLine("DoAutoMapVote: no maps for the vote. Exit with error.");
            Logger.LogError("DoAutoMapVote: no maps for the vote. Exit with error.");
            IsVoteInProgress = false;
            if (voteTimer != null)
            {
                try { SimpleKillTimer(voteTimer); } catch (Exception ex) { Logger.LogError(ex, "DoAutoMapVote: Error killing voteTimer"); }
                voteTimer = null;
            }
            return;
        }
        if (Config.VoteSettings.IncludeNoVote)
        {
            if (useWasd)
            {
                GlobalWASDMenu?.Add(_localizer["novote.line"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot) && option != null && option.OptionDisplay != null)
                    {
                        option.Count++;
                        wASDMenu.UpdatePlayersCenterHtml();
                        votePlayers.Add(player.Slot, "novote.line");

                        if (!optionCounts.TryGetValue("novote.line", out int count))
                            optionCounts["novote.line"] = 1;
                        else
                            optionCounts["novote.line"] = count + 1;
                    }
                    CloseAfterMapVote(player);
                    if (useChat)
                        MenuManager.CloseActiveMenu(player);
                }, "novote.line");
            }
            if (useChat)
            {
                GlobalChatMenu?.AddMenuOption(_localizer["novote.line"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot) && option != null && option.Text != null)
                    {
                        votePlayers.Add(player.Slot, "novote.line");

                        if (!optionCounts.TryGetValue("novote.line", out int count))
                            optionCounts["novote.line"] = 1;
                        else
                            optionCounts["novote.line"] = count + 1;
                    }
                    MenuManager.CloseActiveMenu(player);
                    if (useWasd)
                        wASDMenu.manager.CloseMenu(player);
                });
            }
        }

        // Check whether the current map can still be extended.
        bool canExtendMap = Config.VoteSettings.ExtendMapInVote &&
            (Config.VoteSettings.MaxExtendMapCount == 0 || _extendMapCount < Config.VoteSettings.MaxExtendMapCount);

        if (canExtendMap)
        {
            if (useWasd)
            {
                GlobalWASDMenu?.Add(_localizer["extend.map"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot) && option != null && option.OptionDisplay != null)
                    {
                        option.Count++;
                        wASDMenu.UpdatePlayersCenterHtml();
                        votePlayers.Add(player.Slot, "extend.map");

                        if (!optionCounts.TryGetValue("extend.map", out int count))
                            optionCounts["extend.map"] = 1;
                        else
                            optionCounts["extend.map"] = count + 1;
                        _votedMap++;
                        PrintToServerChat("player.choice", player.PlayerName, option.OptionDisplay);
                    }
                    CloseAfterMapVote(player);
                    if (useChat)
                        MenuManager.CloseActiveMenu(player);
                }, "extend.map");
            }
            if (useChat)
            {
                GlobalChatMenu?.AddMenuOption(_localizer["extend.map"], (player, option) =>
                {
                    if (!votePlayers.ContainsKey(player.Slot) && option != null && option.Text != null)
                    {
                        votePlayers.Add(player.Slot, "extend.map");

                        if (!optionCounts.TryGetValue("extend.map", out int count))
                            optionCounts["extend.map"] = 1;
                        else
                            optionCounts["extend.map"] = count + 1;
                        _votedMap++;
                        PrintToServerChat("player.choice", player.PlayerName, option.Text);
                    }
                    MenuManager.CloseActiveMenu(player);
                    if (useWasd)
                        wASDMenu.manager.CloseMenu(player);
                });
            }
        }

        Logger.LogInformation($"List of maps to vote: {string.Join(", ", mapsToVote)}");

        for (i = 0; i < mapsinvote; i++)
        {
            try
            {
                if (useWasd)
                {
                    GlobalWASDMenu?.Add(GetDisplayName(mapsToVote[i]), (player, option) =>
                    {
                        if (!votePlayers.ContainsKey(player.Slot) && option != null && option.OptionDisplay != null)
                        {
                            option.Count++;
                            wASDMenu.UpdatePlayersCenterHtml();
                            mapNameKey = Panorama.IsBuiltInOpen(player) && option.Key != null
                                ? option.Key : GetMapKeyByDisplayNameOrKey(option.OptionDisplay);
                            votePlayers.Add(player.Slot, mapNameKey);

                            if (!optionCounts.TryGetValue(mapNameKey, out int count))
                                optionCounts[mapNameKey] = 1;
                            else
                                optionCounts[mapNameKey] = count + 1;
                            _votedMap++;
                            if (Config.OtherSettings.PrintPlayersChoiceInChat)
                            {
                                PrintToServerChat("player.choice", player.PlayerName, option.OptionDisplay);
                            }
                            else
                            {
                                PrintToPlayerChat(player, "player.choice", player.PlayerName, option.OptionDisplay);
                            }
                        }
                        CloseAfterMapVote(player);
                        if (useChat)
                            MenuManager.CloseActiveMenu(player);
                    }, mapsToVote[i]);
                }
                if (useChat)
                {
                    GlobalChatMenu?.AddMenuOption(GetDisplayName(mapsToVote[i]), (player, option) =>
                    {
                        if (!votePlayers.ContainsKey(player.Slot) && option != null && option.Text != null) // if contains - means we have his vote already and skip this vote
                        {
                            mapNameKey = GetMapKeyByDisplayNameOrKey(option.Text);
                            votePlayers.Add(player.Slot, mapNameKey);

                            if (!optionCounts.TryGetValue(mapNameKey, out int count))
                                optionCounts[mapNameKey] = 1;
                            else
                                optionCounts[mapNameKey] = count + 1;
                            _votedMap++;
                            if (Config.OtherSettings.PrintPlayersChoiceInChat)
                            {
                                PrintToServerChat("player.choice", player.PlayerName, option.Text);
                            }
                            else
                            {
                                PrintToPlayerChat(player, "player.choice", player.PlayerName, option.Text);
                            }
                        }
                        MenuManager.CloseActiveMenu(player);
                        if (useWasd)
                            wASDMenu.manager.CloseMenu(player);
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"An error occurred during voting menu preparation: {ex.Message}");
                Logger.LogError($"An error occurred during voting menu preparation: {ex.Message}");
            }
        }

        if (useChat && GlobalChatMenu != null)
        {
            GlobalChatMenu.PostSelectAction = CounterStrikeSharp.API.Modules.Menu.PostSelectAction.Close;
        }

        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        bool playSound = !string.IsNullOrEmpty(Config.OtherSettings.VoteStartSound);

        foreach (var player in playerEntities)
        {
            if (!Config.VoteSettings.SpectatorsCanVote && player.Team == CsTeam.Spectator)
                continue;
            if (useChat && GlobalChatMenu != null)
                MenuManager.OpenChatMenu(player, GlobalChatMenu!);
            if (useWasd)
                TryOpenWASDMenu(player);
            if (playSound)
                player.ExecuteClientCommand("play " + Config.OtherSettings.VoteStartSound);
        }

        voteResultTimer = AddTimer((float)timeToMapVote, () =>
        {
            voteResultTimer = null;
            TimerVoteMap(changeTime);
        }, TimerFlags.STOP_ON_MAPCHANGE);
        Logger.LogInformation($"TimerVoteMap started to trigger in {timeToMapVote}");
    }
    private void TryOpenWASDMenu(CCSPlayerController pl)
    {
        if (MCCoreAPI.GGMC_IsPlayerActiveMenu(pl.Slot))
        {
            if (players[pl.Slot] != null &&
                players[pl.Slot].ActivateMenu == null &&
                Config.VoteSettings.VotingTime - 2 > 0)
            {
                int slot = pl.Slot;
                players[slot].TimerCounts = Config.VoteSettings.VotingTime - 2;
                players[slot].ActivateMenu = AddTimer(1.0f, () =>
                {
                    if (players[slot] != null && players[slot].ActivateMenu != null)
                    {
                        if (players[slot].TimerCounts-- < 0)
                        {
                            try
                            {
                                players[slot].ActivateMenu?.Kill();
                            }
                            catch (SystemException)
                            {

                            }
                            players[slot].ActivateMenu = null;
                            return;
                        }
                        var plr = Utilities.GetPlayerFromSlot(slot);
                        if (plr != null && IsValidPlayer(plr))
                        {
                            if (!MCCoreAPI.GGMC_IsPlayerActiveMenu(slot))
                            {
                                try
                                {
                                    players[slot].ActivateMenu?.Kill();
                                }
                                catch (SystemException)
                                {

                                }
                                players[slot].ActivateMenu = null;
                                players[slot].TimerCounts = -1;
                                wASDMenu.manager.OpenMainMenu(plr, GlobalWASDMenu);
                            }
                        }
                        else
                        {
                            Logger.LogError($"ERROR: Can't get player controller for slot {slot} to activate menu");
                        }
                    }
                }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
            }
            else
            {
                Logger.LogError($"ERROR: Can't start ActivateMenu timer for player slot {pl.Slot}");
            }
        }
        else
        {
            wASDMenu.manager.OpenMainMenu(pl, GlobalWASDMenu);
        }
    }

    [GameEventHandler(HookMode.Post)]
    public HookResult OnChat(EventPlayerChat @event, GameEventInfo info)
    {
        var player = Utilities.GetPlayerFromUserid(@event.Userid);
        if (player == null || !IsValidPlayer(player) || !canVote)
            return HookResult.Continue;

        var chatText = @event.Text.Trim();
        if (IsChatCommand(chatText, "rtv"))
        {
            RtvCommand(player, null!);
            return HookResult.Handled;
        }
        else if (IsChatCommand(chatText, "rtm") || IsChatCommand(chatText, "css_rtm"))
        {
            MapPoolCommand(player, null!);
            return HookResult.Handled;
        }
        else if (chatText.StartsWith("nominate", StringComparison.OrdinalIgnoreCase) || chatText.StartsWith("yd", StringComparison.OrdinalIgnoreCase))
        {
            Nominate(player, @event.Text);
            return HookResult.Handled;
        }
        else if (chatText.StartsWith("nextmap", StringComparison.OrdinalIgnoreCase))
        {
            PrintNextMap(player, null!);
            return HookResult.Handled;
        }
        return HookResult.Continue;
    }

    private static bool IsChatCommand(string text, string command)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var trimmed = text.Trim();
        if (trimmed.StartsWith("!"))
            trimmed = trimmed.Substring(1);
        if (trimmed.StartsWith("/"))
            trimmed = trimmed.Substring(1);
        return trimmed.Equals(command, StringComparison.OrdinalIgnoreCase);
    }

    [ConsoleCommand("timeleft", "Get the time left")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void TimeLeftCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (!IsValidPlayer(caller))
        {
            Console.WriteLine("Invalid rtv caller");
            return;
        }
        if (Config.TimeLimitSettings.VoteDependsOnTimeLimit && TimeLimitValue > 0)
        {
            int timePassed = (int)(DateTime.Now - timeLimitStartEventTime).TotalSeconds;
            int remainingTime = (int)TimeLimitValue * 60 - timePassed;
            int minutesLeft = remainingTime / 60; // Get the total minutes
            int secondsLeft = remainingTime % 60; // Get the remaining seconds
            caller.PrintToChat(Localizer["time.left", minutesLeft, secondsLeft]);
        }
        if (Config.WinDrawSettings.VoteDependsOnRoundWins)
        {
            int roundsLeft = roundsManager.RemainingRounds;
            if (roundsLeft > 0)
                caller.PrintToChat(Localizer["rounds.left", roundsLeft]);

            int winsLeft = roundsManager.RemainingWins;
            if (winsLeft > 0)
                caller.PrintToChat(Localizer["wins.left", winsLeft]);
        }
        //*********************** add message if both are not set ************************************
    }

    [ConsoleCommand("nominate", "Nominate")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void NominateCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (IsValidPlayer(caller))
        {
            Nominate(caller, command.GetCommandString);
        }
    }

    private void Nominate(CCSPlayerController player, string command)
    {
        if (IsValidPlayer(player) && canVote)
        {
            if (Config.VoteSettings.AllowNominate)
            {
                if (!string.IsNullOrEmpty(_roundEndMap))
                {
                    player.PrintToChat(Localizer["no.nomination"]);
                    return;
                }
                if (nominatedMaps.Count < Config.VoteSettings.MapsInVote)
                {
                    string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length > 1)
                    {
                        TryNominate(player, words[1]);
                    }
                    else
                    {
                        Logger.LogInformation($"{player.PlayerName} wants to nominate map");
                        GGMCNominationMenu(player);
                        //                if (GGMCNominationMenu (player) == Nominations.NotNow)
                        //                    PrintToPlayerChat(player, "not.now");
                    }
                }
                else
                {
                    PrintToPlayerChat(player, "nominated.enough");
                }
            }
            else
            {
                PrintToPlayerChat(player, "nominate.notallowed");
            }
        }
        else
        {
            PrintToPlayerChat(player, "no.nomination");
        }
    }

    [ConsoleCommand("yd", "Nominate")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void YDCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (IsValidPlayer(caller))
        {
            YD(caller, command.GetCommandString);
        }
    }

    private void YD(CCSPlayerController player, string command)
    {
        if (IsValidPlayer(player) && canVote)
        {
            if (Config.VoteSettings.AllowNominate)
            {
                if (!string.IsNullOrEmpty(_roundEndMap))
                {
                    player.PrintToChat(Localizer["no.nomination"]);
                    return;
                }
                if (nominatedMaps.Count < Config.VoteSettings.MapsInVote)
                {
                    string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length > 1)
                    {
                        TryNominate(player, words[1]);
                    }
                    else
                    {
                        Logger.LogInformation($"{player.PlayerName} wants to nominate map");
                        GGMCNominationMenu(player);
                        //                if (GGMCNominationMenu (player) == Nominations.NotNow)
                        //                    PrintToPlayerChat(player, "not.now");
                    }
                }
                else
                {
                    PrintToPlayerChat(player, "nominated.enough");
                }
            }
            else
            {
                PrintToPlayerChat(player, "nominate.notallowed");
            }
        }
        else
        {
            PrintToPlayerChat(player, "no.nomination");
        }
    }

    [ConsoleCommand("rtv", "Roke the vote")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void RtvCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (!IsValidPlayer(caller))
        {
            Console.WriteLine("Invalid rtv caller");
            return;
        }
        if (Config.RTVSettings.AllowRTV)
        {
            UpdateLowPlayerMode(false);
            if (IsLowPlayerModeActive())
            {
                int currentPlayers = GetRealClientCount(false);
                int limit = Config.OtherSettings.LowPlayerMaxPlayers;
                PrintToPlayerChat(caller, "lowplayers.rtv.pool", currentPlayers, limit);
            }
            //Работает таймер задержки
            if (_timerManager.IsTimerRunning("rtvTimer"))
            {
                int remainingTime = rtvCoolDownDuration - (int)(DateTime.Now - rtvCooldownStartTime).TotalSeconds;
                if (remainingTime > 0)
                {
                    caller.PrintToChat(Localizer["nortv.time", remainingTime]);
                    return;
                }
                else
                {
                    KillRTVtimer();
                    Logger.LogWarning("forced to kill rtvTimer.");
                }
            }
            if (_roundEndMap != null && _roundEndMap.Length > 0)
            {
                caller.PrintToChat(Localizer["nortv.now"]);
                return;
            }
            if (Config.RTVSettings.NoRTVafterRoundsPlayed > 0)
            {
                if (gameRules == null)
                {
                    InitGameRules();
                }

                if (gameRules?.TotalRoundsPlayed > Config.RTVSettings.NoRTVafterRoundsPlayed)
                {
                    caller.PrintToChat(Localizer["nortv.now"]);
                    Logger.LogInformation("Skipped rtv call because played more rounds that allowed for rtv.");
                    return;
                }

            }
            if (players[caller.Slot] != null)
            {
                if (players[caller.Slot].VotedRtv)
                {
                    Console.WriteLine($"Player {caller.PlayerName} {caller.Slot} already voted");
                    caller.PrintToChat(Localizer["already.rtv", rtv_need_more]);
                }
                else
                {
                    if (canRtv)
                    {
                        Logger.LogInformation($"{caller.PlayerName} voted rtv");
                        players[caller.Slot].VotedRtv = true;
                        if (IsRTVThreshold())  // если достаточно голосов - запускаем голосование
                        {
                            StartRTV();
                            return;
                        }
                        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
                        if (playerEntities != null && playerEntities.Any())
                        {
                            foreach (var playerController in playerEntities)
                            {
                                PrintToPlayerChat(playerController, "rtv.entered", caller.PlayerName);
                                if (!players[playerController.Slot].SeenRtv)
                                {
                                    players[playerController.Slot].SeenRtv = true;
                                    PrintToPlayerChat(playerController, "rtv.info");
                                }
                                PrintToPlayerChat(playerController, "more.required", rtv_need_more);
                            }
                        }
                    }
                    else
                    {
                        caller.PrintToChat(Localizer["nortv.now"]);
                    }
                }
            }
        }
        else
        {
            caller.PrintToChat(Localizer["nortv.allowed"]);
        }
    }

    [ConsoleCommand("setnextmap", "Set Next Map")]
    [RequiresPermissions("@css/changemap")]
    public void SetNextMapCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (!string.IsNullOrEmpty(command.ArgString))
        {
            string playerName = "";
            if (IsValidPlayer(caller))
            {
                playerName = caller.PlayerName;
            }
            if (string.IsNullOrEmpty(playerName))
            {
                Logger.LogInformation($"set next map requested for {command.ArgString}");
            }
            else
            {
                Logger.LogInformation($"{playerName} requested to set next map: {command.ArgString}");
            }
            if (Maps_from_List.ContainsKey(command.ArgString))
            {
                DoMapChange(command.ArgString, SSMC_ChangeMapTime.ChangeMapTime_MapEnd);
                Logger.LogInformation($"Next map set: {command.ArgString}");
                if (!string.IsNullOrEmpty(playerName))
                {
                    PrintToPlayerChat(caller, "nextmap.info", command.ArgString);
                }
            }
            else
            {
                Logger.LogInformation($"{command.ArgString} is not in the map list");
                if (!string.IsNullOrEmpty(playerName))
                {
                    PrintToPlayerChat(caller, "no.map", command.ArgString);
                }
            }
        }
    }

    [ConsoleCommand("revote", "Revote")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void RevoteCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (!IsValidPlayer(caller))
        {
            Console.WriteLine("Invalid revote caller");
            return;
        }

        if (!IsVoteInProgress)
        {
            caller.PrintToChat(Localizer["noactive.vote"]);
            return;
        }
        if (!Config.VoteSettings.SpectatorsCanVote && caller.Team == CsTeam.Spectator)
            return;
        if (Panorama.Enabled && GlobalWASDMenu is PanoramaMenu panorama)
        {
            if (!Panorama.SetVoted(caller, panorama, false) &&
                Panorama.OpenBuiltIn(caller, panorama) != PanoramaOpenResult.Opened)
                return;

            if (votePlayers.Remove(caller.Slot, out var previous))
            {
                if (optionCounts.TryGetValue(previous, out int number))
                {
                    if (number <= 1)
                        optionCounts.Remove(previous);
                    else
                        optionCounts[previous] = number - 1;
                }
                panorama.RetractVote(key: previous);
                if (previous != "novote.line")
                    _votedMap = Math.Max(0, _votedMap - 1);
                wASDMenu.UpdatePlayersCenterHtml();
            }
            return;
        }
        if (votePlayers.TryGetValue(caller.Slot, out string? voteResult))
        {
            if (voteResult != null && optionCounts.TryGetValue(voteResult, out int count))
            {
                optionCounts[voteResult] = count - 1;
                votePlayers.Remove(caller.Slot);
            }
            else
            {
                Logger.LogError($"Should be recorded vote for {caller.PlayerName} but it is absent.");
            }
        }
        if (GlobalChatMenu != null)
        {
            MenuManager.OpenChatMenu(caller, GlobalChatMenu);
        }
        if (GlobalWASDMenu != null)
        {
            if (!string.IsNullOrEmpty(voteResult))
            {
                GlobalWASDMenu.RetractVote(null, voteResult);
                wASDMenu.UpdatePlayersCenterHtml();
            }
            wASDMenu.manager.OpenMainMenu(caller, GlobalWASDMenu);
        }
    }

    [ConsoleCommand("nextmap", "NextMap")]
    public void PrintNextMap(CCSPlayerController caller, CommandInfo command)
    {
        Logger.LogInformation($"Nextmap {(_roundEndMap != null ? _roundEndMap : " _roundEndMap null")}");
        if (IsValidPlayer(caller))
        {
            if (_roundEndMap != null && _roundEndMap.Length > 0)
            {
                if (Config.OtherSettings.PrintNextMapForAll)
                {
                    PrintToServerChat("nextmap.info", _roundEndMap);
                }
                else
                {
                    PrintToPlayerChat(caller, "nextmap.info", _roundEndMap);
                }
            }
            else
            {
                PrintToPlayerChat(caller, "nextmap.none");
            }
        }
        else
        {
            if (_roundEndMap != null && _roundEndMap.Length > 0)
                Console.WriteLine($"Next Map: {_roundEndMap}");
            else
                Console.WriteLine($"No Next Map yet.");
        }
    }

    [ConsoleCommand("css_maps", "Change maps menu.")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    [RequiresPermissions("@css/changemap")]
    public void MapMenuCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (!IsValidPlayer(caller))
        {
            return;
        }
        if (IsVoteInProgress)
        {
            caller.PrintToChat(Localizer["vote.inprogress"]);
            return;
        }
        IWasdMenu menu = Panorama.Enabled && AdminPanorama(null)
            ? new PanoramaMenu
            {
                Template = PanoramaMenuManager.Admin,
                FreezePlayer = Config.MenuSettings.FreezeAdminInMenu,
                TitleText = player => PanoramaText(player, "maps.menu"),
                CanSelect = CanChangeMaps
            }
            : wASDMenu.manager.CreateMenu(Localizer["maps.menu"], Config.MenuSettings.FreezeAdminInMenu);
        using var culture = Panorama.Enabled && menu is PanoramaMenu
            ? new WithTemporaryCulture(caller.GetLanguage()) : null;
        menu.Add(Localizer["change.map"], AdminChangeMapHandle); // Simply change the map
        menu.Add(Localizer["votefor.map"], AdminStartVotesMapHandle); // Start voting for map
        menu.Add(Localizer["vote.changeornot"], VotesForChangeMapHandle); // Start voting to change map or not
        menu.Add(Localizer["set.nextmap"], AdminSetNextMapHandle); // Choose and set next map
        menu.Add(Localizer["pool.switch.menu"], AdminPoolSwitchHandle); // Switch map pool
        menu.Add(Localizer["pool.vote.menu"], AdminPoolVoteHandle); // Start pool vote
        wASDMenu.manager.OpenMainMenu(caller, menu);
    }

    [ConsoleCommand("ggmc_mapvote_start", "Start map vote.")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void MapVoteCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (IsPoolVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Pool vote in progress. Skip votes");
            if (caller != null && IsValidPlayer(caller))
                PrintToPlayerChat(caller, "poolvote.inprogress");
            else
                Console.WriteLine(Localizer["poolvote.inprogress"]);
            return;
        }
        if (IsVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Another vote active when ggmc_mapvote_start. Skip votes");
            return;
        }
        Logger.LogInformation("MapVoteCommand: ggmc_mapvote_start votes");
        int voteDuration = Config.VoteSettings.VotingTime;
        if (command != null && command.ArgCount > 1)
        {
            if (int.TryParse(command.ArgByIndex(1), out int intValue) && intValue > 0 && intValue < 59)
            {
                voteDuration = intValue;
            }
        }
        BeginMapVote(null!, voteDuration, SSMC_ChangeMapTime.ChangeMapTime_MapEnd, GetVoteMenuMode(), "MapVoteCommand");
    }
    [ConsoleCommand("ggmc_mapvote_with_change", "Start map vote and change after the result.")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void MapVoteChangeCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (IsPoolVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Pool vote in progress. Skip votes");
            if (caller != null && IsValidPlayer(caller))
                PrintToPlayerChat(caller, "poolvote.inprogress");
            else
                Console.WriteLine(Localizer["poolvote.inprogress"]);
            return;
        }
        if (IsVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Another vote active when ggmc_mapvote_with_change. Skip votes");
            return;
        }
        Logger.LogInformation("MapVoteChangeCommand: ggmc_mapvote_with_change start votes");
        int voteDuration = Config.VoteSettings.VotingTime;
        if (command != null && command.ArgCount > 1)
        {
            if (int.TryParse(command.ArgByIndex(1), out int intValue) && intValue > 0 && intValue < 59)
            {
                voteDuration = intValue;
            }
        }
        BeginMapVote(null!, voteDuration, SSMC_ChangeMapTime.ChangeMapTime_Now, GetVoteMenuMode(), "MapVoteChangeCommand");
    }
    [ConsoleCommand("ggmc_auto_mapchange", "Automatically change the map to a random map.")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void AutoMapChangeCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (IsVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Another vote active when ggmc_auto_mapchange. Skip change");
            return;
        }
        GGMCDoAutoMapChange();
    }
    [ConsoleCommand("ggmc_change_nextmap", "Change the map to a voted map or set next level.")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void ChangeNextMapCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (IsVoteInProgress)
        {
            Logger.LogInformation("MapVoteCommand: Another vote active when ggmc_change_nextmap. Skip change");
            return;
        }
        if (string.IsNullOrEmpty(_roundEndMap))
        {
            Logger.LogInformation("ggmc_change_nextmap called, change to random map.");
            GGMCDoAutoMapChange();
        }
        else
        {
            Logger.LogInformation($"ggmc_change_nextmap called, change to {_roundEndMap}");
            DoMapChange(_roundEndMap);
        }
    }
    [ConsoleCommand("ggmc_nortv", "Turn off rtv")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void NoRtvCommand(CCSPlayerController? caller, CommandInfo command) // turn off rtv feature
    {
        canRtv = false;
    }

    [ConsoleCommand("ggmap", "Change map")]
    [RequiresPermissions("@css/changemap")]
    public void QuickChangeMapCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (command == null || command.ArgCount < 1)
        {
            if (IsValidPlayer(caller))
                caller.PrintToChat(Localizer["ggmap.usage"]);
            else
                Console.WriteLine(Localizer["ggmap.usage"]);
            return;
        }
        string mapguess = command.ArgString;
        if (IsValidPlayer(caller))
        {
            Logger.LogInformation($"{caller.PlayerName} requested ggmap for {mapguess}");
        }
        else
        {
            Logger.LogInformation($"Console requested ggmap for {mapguess}");
        }
        if (maplist.Contains(mapguess))
        {
            DoMapChange(mapguess, SSMC_ChangeMapTime.ChangeMapTime_Now);
        }
        else
        {
            string[] mapnames = FindSimilarMaps(mapguess, maplist);
            if (mapnames.Length == 0)
            {
                if (IsValidPlayer(caller))
                    caller.PrintToChat(Localizer["ggmap.nomaps"]);
                else
                    Console.WriteLine(Localizer["ggmap.nomaps"]);
            }
            else if (mapnames.Length == 1)
            {
                if (IsValidPlayer(caller))
                    caller.PrintToChat(Localizer["ggmap.change"]);
                else
                    Console.WriteLine(Localizer["ggmap.change"]);
                DoMapChange(mapnames[0], SSMC_ChangeMapTime.ChangeMapTime_Now);
            }
            else
            {
                if (IsValidPlayer(caller))
                    caller.PrintToChat(string.Join(" ", mapnames));
                else
                    Console.WriteLine(string.Join(" ", mapnames));
            }
        }
    }
    [ConsoleCommand("reloadmaps", "Reload maps")]
    [RequiresPermissions("@css/changemap")]
    public void ReloadMapsCommand(CCSPlayerController caller, CommandInfo command)
    {
        canVote = ReloadMapcycle();
        if (canVote)
        {
            if (MCCoreAPI != null)
            {
                try
                {
                    MCCoreAPI.RaiseCanVoteEvent();
                }
                catch (Exception ex)
                {
                    Server.NextFrame(() =>
                    {
                        Logger.LogError($"[MC API ERROR] RaiseCanVoteEvent returned exception: {ex.Message}");
                    });
                }
            }
            if (IsValidPlayer(caller))
            {
                caller.PrintToChat("Map file reloaded");
            }
            else
            {
                Console.WriteLine("Map file reloaded");
            }
        }
        else
        {
            if (IsValidPlayer(caller))
            {
                caller.PrintToChat("Map file reloaded but vote is not allowed. See logs");
            }
            else
            {
                Console.WriteLine("Map file reloaded but vote is not allowed. See logs");
            }
        }
    }
    [ConsoleCommand("mapweights", "Check map weights")]
    public void CheckMapWeightsCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (caller != null && IsValidPlayer(caller))
        {
            foreach (var mapcheck in Maps_from_List)
            {
                caller.PrintToChat($"{mapcheck.Key} weight: {(mapcheck.Value.Weight == -1 ? Config.OtherSettings.DefaultMapWeight : mapcheck.Value.Weight)}");
            }
        }
        else
        {
            Console.WriteLine($"Map weights (default {Config.OtherSettings.DefaultMapWeight}):");
            foreach (var mapcheck in Maps_from_List)
            {
                Console.WriteLine($"{mapcheck.Key} weight: {(mapcheck.Value.Weight == -1 ? Config.OtherSettings.DefaultMapWeight : mapcheck.Value.Weight)}");
            }
        }
    }
    private static string RemovePrefixesAndEndings(string mapName)
    {
        // Define the prefixes and endings to remove
        string[] prefixes = { "aim_", "ar_", "cs_", "de_", "dm_", "fy_", "gg_" };
        string[] endings = { "_gg1", "_csgo" };

        // Remove prefixes
        foreach (string prefix in prefixes)
        {
            if (mapName.StartsWith(prefix))
            {
                mapName = mapName.Substring(prefix.Length);
                break;
            }
        }

        // Remove endings
        foreach (string ending in endings)
        {
            if (mapName.EndsWith(ending))
            {
                mapName = mapName.Substring(0, mapName.Length - ending.Length);
                break;
            }
        }

        return mapName;
    }
    private static double DiceCoefficient(string s1, string s2)
    {
        HashSet<char> set1 = new HashSet<char>(s1);
        HashSet<char> set2 = new HashSet<char>(s2);

        int intersection = 2 * set1.Intersect(set2).Count();
        int union = set1.Count + set2.Count;

        return (double)intersection / union;
    }
    private static string[] FindSimilarMaps(string input, List<string> mapNames)
    {
        input = RemovePrefixesAndEndings(input);

        // First filter: Use Dice Coefficient to find maps with a coefficient greater than 0.79
        List<string> potentialMatches = mapNames
            .Where(map => DiceCoefficient(input, RemovePrefixesAndEndings(map)) > 0.79)
            .ToList();

        // Second filter: Add maps that contain the search string if not more than 4
        int maxContainingMaps = 4;

        List<string> containingMatches = mapNames
            .Where(map => map.Contains(input) && !potentialMatches.Contains(map))
            .Take(maxContainingMaps)
            .ToList();

        // Combine the results from both filters
        List<string> result = potentialMatches.Concat(containingMatches).ToList();

        return result.ToArray();
    }
    private void EndOfVotes()
    {
        if (++VotesCounter < timeToVote)
        {
            /*            if ( VotesCounter < 5)
                        {
                            PlaySound(null, Config.VoteEndSound);
                        } */
            var seconds = timeToVote - VotesCounter;
            if (seconds > 0 && seconds < 6)
            {
                var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
                if (playerEntities != null && playerEntities.Any())
                {
                    foreach (var playerController in playerEntities)
                    {
                        PrintToPlayerCenter(playerController, "timetovote.left", seconds);
                    }
                }
            }
            return;
        }
        if (voteTimer != null)
        {
            try
            {
                SimpleKillTimer(voteTimer);
            }
            catch (System.Exception)
            {
                Server.NextFrame(() =>
                {
                    Logger.LogError("Error killing voteTimer timer");
                });
            }
            voteTimer = null;
        }
    }
    private void TryNominate(CCSPlayerController player, string map)
    {
        if (nominatedMaps.Contains(map))
        {
            PrintToPlayerChat(player, "nominated.already");
            Logger.LogInformation($"{player.PlayerName} wants to nominate {map}, but it is already nominated");
        }
        else
        {
            Logger.LogInformation($"{player.PlayerName} wants to nominate {map}");
            switch (GGMC_Nominate(map, player))
            {
                case Nominations.Nominated:
                    PrintToPlayerChat(player, "map.nominated", map);
                    Logger.LogInformation($"{player.PlayerName} nominated {map}");
                    break;

                case Nominations.AlreadyNominated:
                    PrintToPlayerChat(player, "already.nominated");
                    Logger.LogInformation($"{player.PlayerName} wants to nominate {map}, but it is already nominated");
                    break;
                case Nominations.NoMap:
                    PrintToPlayerChat(player, "no.map", map);
                    Logger.LogInformation($"{player.PlayerName} wants to nominate {map}, but it is not in the map list");
                    break;

                case Nominations.NotNow:
                    PrintToPlayerChat(player, "not.now");
                    Logger.LogInformation($"{player.PlayerName} wants to nominate {map}, but it is not allowed now");
                    break;

                case Nominations.Error:
                    PrintToPlayerChat(player, "nomination.error");
                    Logger.LogInformation($"{player.PlayerName} wants to nominate {map}, there is an error");
                    break;
            }
        }
    }
    private void GGMCNominationMenu(CCSPlayerController player)
    {
        if (IsValidPlayer(player))
        {
            UpdateLowPlayerMode(false);
            if (!Config.VoteSettings.SpectatorsCanVote && player.Team == CsTeam.Spectator)
                return;
            var menuMode = GetNominationMenuMode();
            bool useWasd = menuMode != MenuMode.Chat;
            bool useChat = menuMode == MenuMode.Chat;
            if (useWasd)
            {
                IWasdMenu nominate_menu = CreateMapsMenuWASD(Handle_Nominations, player, Config.MenuSettings.FreezePlayerInMenu, true, true,
                    panorama: menuMode == MenuMode.Panorama);
                if (nominate_menu != null)
                    wASDMenu.manager.OpenMainMenu(player, nominate_menu);
            }
            if (useChat)
            {
                ChatMenu chatMenu = CreateMapsMenu(Handle_NominationsChat, player, true, true);
                if (chatMenu != null)
                {
                    MenuManager.OpenChatMenu(player, chatMenu);
                }
            }
        }
    }

    [ConsoleCommand("css_rtm", "Vote for map pool")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void MapPoolCommand(CCSPlayerController caller, CommandInfo command)
    {
        if (!IsValidPlayer(caller))
        {
            Console.WriteLine("Invalid pool vote caller");
            return;
        }
        UpdateLowPlayerMode(false);
        if (!IsPoolVoteAllowed(out string reasonKey))
        {
            if (!string.IsNullOrEmpty(reasonKey))
            {
                PrintToPlayerChat(caller, reasonKey);
            }
            return;
        }
        if (_timerManager.IsTimerRunning("poolVoteTimer"))
        {
            int remainingTime = poolVoteCoolDownDuration - (int)(DateTime.Now - poolVoteCooldownStartTime).TotalSeconds;
            if (remainingTime > 0)
            {
                PrintToPlayerChat(caller, "poolvote.time", remainingTime);
                return;
            }
            else
            {
                KillPoolVoteTimer();
                Logger.LogWarning("forced to kill poolVoteTimer.");
            }
        }
        if (players[caller.Slot] == null)
        {
            PrintToPlayerChat(caller, "poolvote.now");
            return;
        }
        if (players[caller.Slot].VotedPoolVote)
        {
            PrintToPlayerChat(caller, "poolvote.already", poolvote_need_more);
            return;
        }
        if (!canPoolVote)
        {
            PrintToPlayerChat(caller, "poolvote.now");
            return;
        }

        Logger.LogInformation($"{caller.PlayerName} voted pool");
        players[caller.Slot].VotedPoolVote = true;
        if (IsPoolVoteThreshold())
        {
            StartPoolVote();
            return;
        }
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var playerController in playerEntities)
            {
                PrintToPlayerChat(playerController, "poolvote.entered", caller.PlayerName);
                if (!players[playerController.Slot].SeenPoolVote)
                {
                    players[playerController.Slot].SeenPoolVote = true;
                    PrintToPlayerChat(playerController, "poolvote.info");
                }
                PrintToPlayerChat(playerController, "poolvote.more.required", poolvote_need_more);
            }
        }
    }
    private void Handle_Nominations(CCSPlayerController player, IWasdMenuOption option)
    {
        if (!IsValidPlayer(player) || option == null || option.OptionDisplay == null)
            return;

        TryNominate(player, Panorama.IsBuiltInOpen(player) && option.Key != null
            ? option.Key : GetMapKeyByDisplayNameOrKey(option.OptionDisplay));

        wASDMenu.manager.CloseMenu(player);
        MenuManager.CloseActiveMenu(player);
    }
    private void Handle_NominationsChat(CCSPlayerController player, ChatMenuOption option)
    {
        if (!IsValidPlayer(player) || option == null || option.Text == null)
            return;

        TryNominate(player, GetMapKeyByDisplayNameOrKey(option.Text));
        MenuManager.CloseActiveMenu(player);
        wASDMenu.manager.CloseMenu(player);
    }
    private Nominations GGMC_Nominate(string map, CCSPlayerController player)
    {
        if (IsNominated(map))
            return Nominations.Nominated;

        int numplayers = GetRealClientCount(false);
        if (numplayers == 0) numplayers = 1;
        bool can_be_nominated = false, found = false;
        UpdateLowPlayerMode(false);
        var mapPool = GetActiveMapPool();
        foreach (var mapcheck in mapPool)
        {
            if (mapcheck.Key == map)
            {
                found = true;
                if ((mapcheck.Value.MinPlayers != 0 && numplayers < mapcheck.Value.MinPlayers) || (mapcheck.Value.MaxPlayers != 0 && numplayers > mapcheck.Value.MaxPlayers) || _playedMaps.Contains(mapcheck.Key.ToLower()) || (Config.VoteSettings.RememberNominatedMaps > 0 && _recentlyNominatedMaps.Contains(mapcheck.Key.ToLower())))
                {
                    break;
                }
                can_be_nominated = true;
                break;
            }
        }
        if (!found) return Nominations.NoMap;
        if (!can_be_nominated) return Nominations.NotNow;
        nominatedMaps.Add(map);
        if (players[player.Slot].HasProposedMaps())
            nominatedMaps.Remove(players[player.Slot].ProposedMaps);
        players[player.Slot].ProposedMaps = map;
        PrintToServerChat("player.nominated", player.PlayerName, map);
        return Nominations.Nominated;
    }
    private bool IsNominated(string map)
    {
        return nominatedMaps.Contains(map);
    }
    private void TimerVoteMap(SSMC_ChangeMapTime changeTime = SSMC_ChangeMapTime.ChangeMapTime_Now)
    {
        if (GlobalWASDMenu is { } panorama && Panorama.HasLegacy(panorama))
            Panorama.FinishLegacy(panorama, Config.VoteSettings.EndMapVoteKeepPanorama);
        else if (GlobalWASDMenu != null)
        {
            var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
            if (playerEntities != null && playerEntities.Any())
            {
                foreach (var player in playerEntities)
                {
                    wASDMenu.manager.CloseActiveMenu(GlobalWASDMenu);
                }
            }
        }
        GlobalChatMenu = null;
        GlobalWASDMenu = null;

        if (mapsToVote.Count > 0)
        {
            var random = Random.Shared;
            if (_votedMap == 0 || optionCounts.Count == 0)
            {
                _selectedMap = mapsToVote[random.Next(mapsToVote.Count)];
                PrintToServerChat("randommap.selected", _selectedMap);
                Logger.LogInformation($"TimerVoteMap: selected random map {_selectedMap}");
            }
            else
            {
                if (optionCounts.ContainsKey("novote.line")) // Remove "novote.line" from optionCounts if present
                {
                    optionCounts.Remove("novote.line");
                }
                if (optionCounts.Count == 0)
                {
                    _selectedMap = mapsToVote[random.Next(mapsToVote.Count)];
                    PrintToServerChat("randommap.selected", _selectedMap);
                    Logger.LogInformation($"TimerVoteMap: selected random map {_selectedMap}");
                }
                else
                {
                    // Find the maximum number of votes
                    int maxVotes = optionCounts.Values.Max();

                    // Get all maps with the maximum number of votes
                    var winningMaps = optionCounts.Where(kv => kv.Value == maxVotes).Select(kv => kv.Key).ToList();

                    // Choose a random map from the winning maps
                    if (winningMaps.Count == 1)
                    {
                        _selectedMap = winningMaps[0];
                    }
                    else if (winningMaps.Count > 1)
                    {
                        var rand = random.Next(0, winningMaps.Count - 1);
                        _selectedMap = winningMaps[rand];
                    }
                    else
                    {
                        Logger.LogInformation($"winningMaps.Count {winningMaps.Count}, something wrong");
                    }
                    Logger.LogInformation($"[Selected map] {_selectedMap}");
                }
            }
            if (_selectedMap != null)
            {
                if (Config.DiscordSettings.DiscordWebhook != "" && Config.DiscordSettings.DiscordMessageAfterVote && _selectedMap != "extend.map")
                {
                    _ = webhookService.SendWebhookMessage(_selectedMap, GetDisplayName(_selectedMap));
                }

                // 保存被提名的地图到冷却列表
                if (Config.VoteSettings.RememberNominatedMaps > 0 && nominatedMaps.Count > 0)
                {
                    foreach (var mapInVote in nominatedMaps)
                    {
                        string mapKeyLower = mapInVote.ToLower();
                        if (!_recentlyNominatedMaps.Contains(mapKeyLower))
                        {
                            _recentlyNominatedMaps.Add(mapKeyLower);
                        }
                    }
                    // Remove old cooldown entries beyond the configured limit.
                    while (_recentlyNominatedMaps.Count > Config.VoteSettings.RememberNominatedMaps)
                    {
                        _recentlyNominatedMaps.RemoveAt(0);
                    }
                    Logger.LogInformation($"Maps added to nomination cooldown after vote: {string.Join(", ", nominatedMaps)}");
                }

                IsVoteInProgress = false;
                _roundEndMap = _selectedMap;
                DoMapChange(_selectedMap, changeTime);
                VoteChangeTimerStart(changeTime);

                return;
            }
            Logger.LogInformation($"[TimerVoteMap] no selected map ");
        }
        else
        {
            Logger.LogInformation("TimerVoteMap: mapsToVote.Count <= 0");
        }
        IsVoteInProgress = false;
        GGMCDoAutoMapChange(changeTime);
        VoteChangeTimerStart(changeTime);
    }
    private void VoteChangeTimerStart(SSMC_ChangeMapTime changeTime = SSMC_ChangeMapTime.ChangeMapTime_Now)
    {
        if (Config.VoteSettings.ChangeMapAfterVote && changeTime != SSMC_ChangeMapTime.ChangeMapTime_Now)
        {
            Logger.LogInformation($"Vote has been done. Start change map timer after the vote in {Config.OtherSettings.DelayBeforeChangeSeconds}");
            if (voteEndChange != null)
            {
                var timerKill = voteEndChange;
                Server.NextFrame(() =>
                {
                    timerKill.Kill();
                });
            }
            voteEndChange = AddTimer(Config.OtherSettings.DelayBeforeChangeSeconds, () =>
            {
                voteEndChange = null;
                if (!string.IsNullOrEmpty(_roundEndMap) && _roundEndMap != "extend.map")
                {
                    Logger.LogInformation($"TimerVoteMap: ChangeMapInFive - {_roundEndMap}");
                    ChangeMapInFive(_roundEndMap);
                }
                else
                {
                    Logger.LogInformation($"TimerVoteMap: Can't call ChangeMapInFive");
                }
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }
    }
    private void ResetData(string Reason, bool stopVoteTimers = false)
    {
        Logger.LogInformation($"ResetData from {Reason}");
        ResetMapVoteTimers(stopVoteTimers);
        IsVoteInProgress = false;
        IsPoolVoteInProgress = false;
        _mapVoteQueued = false;
        nominatedMaps.Clear();
        mapsToVote.Clear();
        _selectedMap = null;
        _roundEndMap = null;
        MapToChange = "";
        _votedMap = 0;
        optionCounts = new Dictionary<string, int>(0);
        poolOptionCounts = new Dictionary<string, int>(0);
        poolVotePlayers.Clear();
        PoolChatMenu = null;
        PoolWASDMenu = null;
        rtvRestartProblems = 0;
        poolVoteRestartProblems = 0;
        roundsManager.InitialiseMap();
        GlobalChatMenu = null;
        GlobalWASDMenu = null;
        _timeLimitVoteRoundStart = false;
        _timeLimitVoteRoundEnd = false;
        TimeLimitExtends = 0;
        _extendMapCount = 0;
        timeLimitStartEventTime = DateTime.MinValue;
        CleanPoolVoteArrays();
    }
    private void ClearPoolState()
    {
        nominatedMaps.Clear();
        mapsToVote.Clear();
        _selectedMap = null;
        _roundEndMap = null;
        MapToChange = "";
        _votedMap = 0;
        optionCounts = new Dictionary<string, int>(0);
        poolOptionCounts = new Dictionary<string, int>(0);
        poolVotePlayers.Clear();
        foreach (var player in players)
        {
            if (player != null)
            {
                player.ProposedMaps = "";
                player.selectedMaps.Clear();
            }
        }
    }
    private static bool IsValidPlayer(CCSPlayerController? p)
    {
        if (p != null && p.IsValid && p.SteamID.ToString().Length == 17 &&
                p.Connected == PlayerConnectedState.Connected && !p.IsBot && !p.IsHLTV)
        {
            return true;
        }
        return false;
    }
    private static int GetRealClientCount(bool inGameOnly = true)
    {
        int clients = 0;
        try
        {
            var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
            if (playerEntities != null && playerEntities.Any())
            {
                foreach (var playerController in playerEntities)
                {
                    if (inGameOnly && playerController.Team != CsTeam.CounterTerrorist && playerController.Team != CsTeam.Terrorist)
                    {
                        continue;
                    }
                    clients++;
                }
            }
        }
        catch
        {
            return 0;
        }

        return clients;
    }
    private void MakeRTVTimer(int interval)  // таймер для того, чтобы если кто-то напишет rtv, ему написали, через сколько секунд можно
    {
        if (interval > 0)
        {
            _timerManager.StartTimer("rtvTimer", interval, Handle_RTVTimer, TimerFlags.STOP_ON_MAPCHANGE);
            canRtv = false;
            rtvCoolDownDuration = interval;
            rtvCooldownStartTime = DateTime.Now;
        }
    }
    private void Handle_RTVTimer()
    {
        canRtv = true;
        rtvCoolDownDuration = 0;
        Logger.LogInformation("rtv cooldown off, rtv is allowed");
    }
    private void MakePoolVoteTimer(int interval)
    {
        if (interval > 0)
        {
            _timerManager.StartTimer("poolVoteTimer", interval, Handle_PoolVoteTimer, TimerFlags.STOP_ON_MAPCHANGE);
            canPoolVote = false;
            poolVoteCoolDownDuration = interval;
            poolVoteCooldownStartTime = DateTime.Now;
        }
    }
    private void Handle_PoolVoteTimer()
    {
        canPoolVote = true;
        poolVoteCoolDownDuration = 0;
        Logger.LogInformation("pool vote cooldown off, pool vote is allowed");
    }
    private bool IsRTVThreshold(bool log = true)
    {
        int total = 0;
        int rtvs = 0;
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var player in playerEntities)
            {
                if (players[player.Slot] != null)
                {
                    if (players[player.Slot].VotedRtv)
                    {
                        rtvs++;
                        total++;
                    }
                    else
                    {
                        if (player.Team == CsTeam.CounterTerrorist
                            || player.Team == CsTeam.Terrorist)
                        {
                            total++;
                        }
                    }
                }
            }
        }

        if (total > 0)
        {
            double percent_now = (double)rtvs / total;

            rtv_need_more = (int)Math.Ceiling((Config.VoteSettings.VotesToWin - percent_now) * total);

            if ((total == 1 && rtvs == 1) || rtv_need_more <= 0)
            {
                Logger.LogInformation($"Successful rtv %: {percent_now}, {rtvs} out of {total}");
                return true;
            }
            else
            {
                if (log)
                    Logger.LogInformation($"Not enough for rtv: % - {percent_now}, {rtvs} out of {total}, {rtv_need_more} need more");
            }
        }
        return false;
    }
    private bool IsPoolVoteThreshold(bool log = true)
    {
        int total = 0;
        int votes = 0;
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var player in playerEntities)
            {
                if (players[player.Slot] != null)
                {
                    if (players[player.Slot].VotedPoolVote)
                    {
                        votes++;
                        total++;
                    }
                    else
                    {
                        if (player.Team == CsTeam.CounterTerrorist
                            || player.Team == CsTeam.Terrorist)
                        {
                            total++;
                        }
                    }
                }
            }
        }

        if (total > 0)
        {
            double needed = Config.PoolVoteSettings.VotesToWin > 0
                ? Config.PoolVoteSettings.VotesToWin
                : Config.VoteSettings.VotesToWin;
            double percent_now = (double)votes / total;
            poolvote_need_more = (int)Math.Ceiling((needed - percent_now) * total);

            if ((total == 1 && votes == 1) || poolvote_need_more <= 0)
            {
                Logger.LogInformation($"Successful pool vote %: {percent_now}, {votes} out of {total}");
                return true;
            }
            else
            {
                if (log)
                    Logger.LogInformation($"Not enough for pool vote: % - {percent_now}, {votes} out of {total}, {poolvote_need_more} need more");
            }
        }
        return false;
    }
    private void StartRTV()
    {
        if (canRtv)
        {
            if (IsVoteInProgress || IsPoolVoteInProgress)
            {
                if (++rtvRestartProblems < 6)
                {
                    AddTimer(10.0f, StartRTV, TimerFlags.STOP_ON_MAPCHANGE);
                    Logger.LogInformation("Starting RTV: another vote in progress, waiting for 10 seconds more.");
                }
                else
                {
                    Logger.LogError("Starting RTV: another vote in progress, waited a minute and stop rtv.");
                }
                return;
            }
            IsVoteInProgress = true;
            CleanRTVArrays();
            Logger.LogInformation("Starting RTV vote");
            MakeRTVTimer(Config.RTVSettings.IntervalBetweenRTV);
            DoAutoMapVote(null!, Config.VoteSettings.VotingTime, SSMC_ChangeMapTime.ChangeMapTime_Now, GetVoteMenuMode());
        }
        else
        {
            Logger.LogInformation("Can't start RTV vote now");
        }
    }
    private void StartPoolVote()
    {
        if (!canPoolVote)
        {
            Logger.LogInformation("Can't start pool vote now");
            return;
        }
        if (IsVoteInProgress || IsPoolVoteInProgress)
        {
            if (++poolVoteRestartProblems < 6)
            {
                AddTimer(10.0f, StartPoolVote, TimerFlags.STOP_ON_MAPCHANGE);
                Logger.LogInformation("Starting pool vote: another vote in progress, waiting for 10 seconds more.");
            }
            else
            {
                Logger.LogError("Starting pool vote: another vote in progress, waited a minute and stop pool vote.");
            }
            return;
        }
        if (!IsPoolVoteAllowed(out _))
        {
            Logger.LogInformation("Pool vote is not allowed now");
            return;
        }
        IsPoolVoteInProgress = true;
        CleanPoolVoteArrays();
        Logger.LogInformation("Starting pool vote");
        MakePoolVoteTimer(Config.PoolVoteSettings.IntervalBetweenVotes);
        StartPoolVoteMenu();
    }
    private void CleanRTVArrays()
    {
        foreach (var player in players)
        {
            if (player != null)
            {
                player.ProposedMaps = "";
                player.VotedRtv = false;
                player.SeenRtv = false;
            }
        }
    }
    private void CleanPoolVoteArrays()
    {
        foreach (var player in players)
        {
            if (player != null)
            {
                player.VotedPoolVote = false;
                player.SeenPoolVote = false;
            }
        }
    }
    private void KillPoolVoteTimer()
    {
        _timerManager.StopTimer("poolVoteTimer");
        canPoolVote = true;
        poolVoteCoolDownDuration = 0;
        CleanPoolVoteArrays();
    }
    private bool IsPoolVoteAllowed(out string reasonKey)
    {
        reasonKey = "";
        if (_poolVoteConfigInvalid)
        {
            reasonKey = "poolvote.config.invalid";
            return false;
        }
        if (!Config.PoolVoteSettings.Enable)
        {
            reasonKey = "poolvote.disabled";
            return false;
        }
        if (!canVote)
        {
            reasonKey = "poolvote.now";
            return false;
        }
        if (MapPools.Count < 2)
        {
            reasonKey = "poolvote.notenoughpools";
            return false;
        }
        if (IsVoteInProgress || IsPoolVoteInProgress)
        {
            reasonKey = "poolvote.now";
            return false;
        }
        if (IsPoolVoteBlockedByUpcomingMapVote())
        {
            reasonKey = "poolvote.too.late";
            return false;
        }
        if (!string.IsNullOrEmpty(_roundEndMap) || _runVoteRoundEnd || _timeLimitVoteRoundStart || _timeLimitVoteRoundEnd)
        {
            reasonKey = "poolvote.too.late";
            return false;
        }
        return true;
    }

    private bool IsPoolVoteBlockedByUpcomingMapVote()
    {
        if (Config.TimeLimitSettings.VoteDependsOnTimeLimit)
        {
            int blockSeconds = Config.PoolVoteSettings.BlockBeforeMapVoteSeconds;
            if (blockSeconds > 0)
            {
                if (_timeLimitTimerStarted)
                {
                    var elapsed = (DateTime.UtcNow - _timeLimitStartTime).TotalSeconds;
                    var remaining = _timeLimitDuration - elapsed;
                    if (remaining <= blockSeconds)
                        return true;
                }
                if (_timeLimitVoteRoundStart || _timeLimitVoteRoundEnd)
                    return true;
            }
        }
        else if (Config.WinDrawSettings.VoteDependsOnRoundWins)
        {
            int blockRounds = Config.PoolVoteSettings.BlockBeforeMapVoteRounds;
            if (blockRounds > 0 && !roundsManager.UnlimitedRounds)
            {
                int threshold = Config.WinDrawSettings.TriggerRoundsBeforeEnd + (blockRounds - 1);
                if (roundsManager.RemainingRounds <= threshold)
                    return true;
                if (roundsManager.CanClinch && roundsManager.RemainingWins <= threshold)
                    return true;
            }
        }
        return false;
    }
    private void StartPoolVoteMenu()
    {
        poolOptionCounts.Clear();
        poolVotePlayers.Clear();
        var menuMode = GetPoolVoteMenuMode();
        bool useWasd = menuMode != MenuMode.Chat;
        bool useChat = menuMode == MenuMode.Chat;

        if (useChat)
        {
            PoolChatMenu = new ChatMenu(_localizer["poolvote.title"]);
            if (PoolChatMenu == null)
            {
                Logger.LogError("PoolChatMenu is null but should not be.");
                IsPoolVoteInProgress = false;
                return;
            }
        }
        if (useWasd)
        {
            PoolWASDMenu = menuMode == MenuMode.Panorama
                ? wASDMenu.manager.CreatePanoramaMenu(_localizer["poolvote.title"], Config.MenuSettings.FreezePlayerInMenu, true)
                : wASDMenu.manager.CreateMenu(_localizer["poolvote.title"], Config.MenuSettings.FreezePlayerInMenu, true);
            if (Panorama.Enabled && PoolWASDMenu is PanoramaMenu panorama)
            {
                var deadline = Server.CurrentTime + Config.PoolVoteSettings.VotingTime;
                panorama.TitleText = player => PanoramaText(player, "poolvote.title");
                panorama.SecondsRemaining = () => Math.Max(0, (int)Math.Ceiling(deadline - Server.CurrentTime));
            }
            if (PoolWASDMenu == null)
            {
                Logger.LogError("PoolWASDMenu is null but should not be.");
                IsPoolVoteInProgress = false;
                return;
            }
        }

        foreach (var pool in MapPools.Keys)
        {
            string poolName = pool;
            if (useWasd)
            {
                PoolWASDMenu?.Add(poolName, (player, option) =>
                {
                    if (!poolVotePlayers.ContainsKey(player.Slot) && option != null && option.OptionDisplay != null)
                    {
                        option.Count++;
                        wASDMenu.UpdatePlayersCenterHtml();
                        poolVotePlayers.Add(player.Slot, poolName);
                        if (!poolOptionCounts.TryGetValue(poolName, out int count))
                            poolOptionCounts[poolName] = 1;
                        else
                            poolOptionCounts[poolName] = count + 1;
                        if (Config.OtherSettings.PrintPlayersChoiceInChat)
                        {
                            PrintToServerChat("poolvote.choice", player.PlayerName, poolName);
                        }
                        else
                        {
                            PrintToPlayerChat(player, "poolvote.choice", player.PlayerName, poolName);
                        }
                    }
                    wASDMenu.manager.CloseMenu(player);
                    if (useChat)
                        MenuManager.CloseActiveMenu(player);
                }, poolName);
            }
            if (useChat)
            {
                PoolChatMenu?.AddMenuOption(poolName, (player, option) =>
                {
                    if (!poolVotePlayers.ContainsKey(player.Slot) && option != null && option.Text != null)
                    {
                        poolVotePlayers.Add(player.Slot, poolName);
                        if (!poolOptionCounts.TryGetValue(poolName, out int count))
                            poolOptionCounts[poolName] = 1;
                        else
                            poolOptionCounts[poolName] = count + 1;
                        if (Config.OtherSettings.PrintPlayersChoiceInChat)
                        {
                            PrintToServerChat("poolvote.choice", player.PlayerName, poolName);
                        }
                        else
                        {
                            PrintToPlayerChat(player, "poolvote.choice", player.PlayerName, poolName);
                        }
                    }
                    MenuManager.CloseActiveMenu(player);
                    if (useWasd)
                        wASDMenu.manager.CloseMenu(player);
                });
            }
        }

        if (useChat && PoolChatMenu != null)
        {
            PoolChatMenu.PostSelectAction = CounterStrikeSharp.API.Modules.Menu.PostSelectAction.Close;
        }

        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var player in playerEntities)
            {
                if (!Config.VoteSettings.SpectatorsCanVote && player.Team == CsTeam.Spectator)
                    continue;
                if (useChat && PoolChatMenu != null)
                    MenuManager.OpenChatMenu(player, PoolChatMenu);
                if (useWasd && PoolWASDMenu != null)
                    wASDMenu.manager.OpenMainMenu(player, PoolWASDMenu);
            }
        }
        PrintToServerChat("poolvote.started");
        poolVoteTimer = AddTimer((float)Config.PoolVoteSettings.VotingTime, TimerPoolVote, TimerFlags.STOP_ON_MAPCHANGE);
    }
    private void TimerPoolVote()
    {
        if (PoolWASDMenu != null)
        {
            var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
            if (playerEntities != null && playerEntities.Any())
            {
                foreach (var player in playerEntities)
                {
                    wASDMenu.manager.CloseActiveMenu(PoolWASDMenu);
                }
            }
        }
        PoolChatMenu = null;
        PoolWASDMenu = null;
        poolVoteTimer = null;
        IsPoolVoteInProgress = false;

        if (poolOptionCounts.Count == 0)
        {
            PrintToServerChat("poolvote.keep");
            TryStartQueuedMapVote();
            return;
        }

        int maxVotes = poolOptionCounts.Values.Max();
        var winningPools = poolOptionCounts.Where(kv => kv.Value == maxVotes).Select(kv => kv.Key).ToList();
        if (winningPools.Count != 1)
        {
            PrintToServerChat("poolvote.keep");
            TryStartQueuedMapVote();
            return;
        }

        string selectedPool = winningPools[0];
        if (string.Equals(selectedPool, ActivePoolName, StringComparison.OrdinalIgnoreCase))
        {
            PrintToServerChat("poolvote.keep");
            TryStartQueuedMapVote();
            return;
        }

        if (SetActivePool(selectedPool, true, true))
        {
            TryStartQueuedMapVote();
            return;
        }
        else
        {
            PrintToServerChat("poolvote.keep");
            TryStartQueuedMapVote();
        }
    }
    private void TryStartQueuedMapVote()
    {
        if (!_mapVoteQueued)
            return;
        if (IsPoolVoteInProgress || IsVoteInProgress)
            return;
        _mapVoteQueued = false;
        Logger.LogInformation("Starting queued map vote after pool vote.");
        StartVote();
    }
    private void PrintToPlayerCenter(CCSPlayerController player, string message, params object[] arguments)
    {
        if (IsValidPlayer(player))
        {
            string text;
            using (new WithTemporaryCulture(player.GetLanguage()))
            {
                text = _localizer[message, arguments];
            }
            player.PrintToCenter(text);
        }
    }
    private void PrintToPlayerChat(CCSPlayerController player, string message, params object[] arguments)
    {
        if (IsValidPlayer(player))
        {
            string text;
            using (new WithTemporaryCulture(player.GetLanguage()))
            {
                text = _localizer[message, arguments];
            }
            player.PrintToChat(text);
        }
    }
    private void PrintToServerCenter(string message, params object[] arguments)
    {
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var player in playerEntities)
            {
                PrintToPlayerCenter(player, message, arguments);
            }
        }
    }
    private void PrintToServerChat(string message, params object[] arguments)
    {
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var player in playerEntities)
            {
                PrintToPlayerChat(player, message, arguments);
            }
        }
    }
    private void PrintToServerCenterHTML(string message, params object[] arguments)
    {
        var playerEntities = Utilities.GetPlayers().Where(p => IsValidPlayer(p));
        if (playerEntities != null && playerEntities.Any())
        {
            foreach (var player in playerEntities)
            {
                PrintToPlayerCenterHTML(player, message, arguments);
            }
        }
    }
    private void PrintToPlayerCenterHTML(CCSPlayerController player, string message, params object[] arguments)
    {
        if (IsValidPlayer(player))
        {
            string text;
            using (new WithTemporaryCulture(player.GetLanguage()))
            {
                text = _localizer[message, arguments];
            }
            player.PrintToCenterHtml(text);
        }
    }
    private string ClearSuffix(string mapName)
    {
        string suffix = " (!)";
        string map;
        if (mapName.EndsWith(suffix))
        {
            map = mapName.Substring(0, mapName.Length - suffix.Length);
        }
        else
        {
            map = mapName;
        }
        return GetMapKeyByDisplayNameOrKey(map);
    }
    private string GetMapKeyByDisplayNameOrKey(string searchString)
    {
        // Check if searchString is a display name
        if (DisplayNameToKeyMap.TryGetValue(searchString, out var key))
        {
            return key;
        }
        if (LowDisplayNameToKeyMap.TryGetValue(searchString, out var lowKey))
        {
            return lowKey;
        }

        // Check if searchString is a key
        if (Maps_from_List.ContainsKey(searchString))
        {
            return searchString;
        }
        if (Config.OtherSettings.LowPlayerMaps != null && Config.OtherSettings.LowPlayerMaps.ContainsKey(searchString))
        {
            return searchString;
        }

        // If no match found, return null
        Logger.LogError($"Tried to search {searchString} in dictionaries and can't find");
        return searchString;
    }
    private string GetDisplayName(string searchString)
    {
        if (Maps_from_List.TryGetValue(searchString, out MapInfo? mapInfo))
        {
            if (mapInfo != null)
            {
                if (!string.IsNullOrEmpty(mapInfo.Display))
                {
                    return mapInfo.Display;
                }
                else
                {
                    return searchString;
                }
            }
            else
            {
                Logger.LogError($"mapInfo null for {searchString} in Maps_from_List");
                return searchString;
            }
        }
        else if (Config.OtherSettings.LowPlayerMaps != null && Config.OtherSettings.LowPlayerMaps.TryGetValue(searchString, out MapInfo? lowMapInfo))
        {
            if (lowMapInfo != null)
            {
                if (!string.IsNullOrEmpty(lowMapInfo.Display))
                {
                    return lowMapInfo.Display;
                }
                else
                {
                    return searchString;
                }
            }
            else
            {
                Logger.LogError($"mapInfo null for {searchString} in LowPlayerMaps");
                return searchString;
            }
        }
        else
        {
            Logger.LogError($"Can't find {searchString} in Maps_from_List");
        }
        return searchString;
    }
    private void StartOrRestartTimeLimitTimer(float duration)
    {
        SimpleKillTimer(_timeLimitTimer);
        _timeLimitDuration = duration;
        _timeLimitTimerStarted = true;
        _timeLimitStartTime = DateTime.UtcNow;
        _timeLimitTimer = AddTimer(duration, TimeLimitTimerHandle, TimerFlags.STOP_ON_MAPCHANGE);
    }
    // Function for cases when TimeLimit is the main trigger, but set the rule to vote and change map at the round end or next round start 
    private void ExtendTimeLimit()
    {
        if (TimeLimitExtends++ > 1)
        {
            TimeLimitTimerHandle();
            return;
        }
        var TimeLimit = ConVar.Find("mp_timelimit");
        if (TimeLimit != null)
        {
            var timeLimitOld = TimeLimit.GetPrimitiveValue<float>();
            if (timeLimitOld > 0)
            {
                TimeLimitValue = timeLimitOld + Config.TimeLimitSettings.MinutesExtendTimeLimitToRoundEnd; // extend time limit for 5 minutes to allow round end
                TimeLimit.SetValue<float>(TimeLimitValue);
                Logger.LogInformation($"TimeLimit extended for {Config.TimeLimitSettings.MinutesExtendTimeLimitToRoundEnd} minutes more to allow Round End or Start Next round");
                AddTimer((float)Config.TimeLimitSettings.MinutesExtendTimeLimitToRoundEnd * 60 + 1.0f, () =>
                {
                    ExtendTimeLimit();
                }, TimerFlags.STOP_ON_MAPCHANGE);
            }
            else
            {
                Logger.LogError("TimeLimit is 0, can't start TimeLimit Timer");
            }
        }
        else
        {
            Logger.LogError("TimeLimit cvar is not found, can't start TimeLimit Timer");
        }
    }
    private void KillRTVtimer()
    {
        _timerManager.StopTimer("rtvTimer");
        canRtv = true;
        rtvCoolDownDuration = 0;
        CleanRTVArrays();
    }
    private void SimpleKillTimer(Timer? parameter)
    {
        if (parameter != null)
        {
            var timerKill = parameter;
            Server.NextFrame(() =>
            {
                timerKill.Kill();
            });
        }
    }
    public enum Nominations
    {
        Nominated = 0,
        AlreadyNominated,
        NoMap,
        NotNow,
        Error
    };
    public enum MenuMode
    {
        Wasd = 0,
        Chat = 1,
        Both = 2,
        Panorama = 3
    }
    public async Task SendWebhookMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            Logger.LogError("SendWebhookMessage called with empty Message");
            return;
        }

        using (var httpClient = new HttpClient())
        {
            try
            {
                var payload = new
                {
                    content = message
                };

                var jsonPayload = Newtonsoft.Json.JsonConvert.SerializeObject(payload);
                var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                // Configure cancellation token if needed (e.g., with a timeout)
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    var response = await httpClient.PostAsync(Config.DiscordSettings.DiscordWebhook, content, cts.Token);

                    // Ensure a successful status code
                    response.EnsureSuccessStatusCode();
                }
            }
            catch (HttpRequestException ex)
            {
                // Log and handle network-related errors
                Console.WriteLine($"HttpRequestException occurred: {ex.Message}");
                // Optionally rethrow or handle the exception in a way that suits your application
                throw;
            }
            catch (TaskCanceledException ex)
            {
                // Handle request timeout scenarios
                Console.WriteLine($"Request timed out: {ex.Message}");
                // Handle accordingly, for example, retry logic or notifying the user
            }
            catch (Exception ex)
            {
                // Catch all other exceptions
                Console.WriteLine($"An error occurred: {ex.Message}");
                // You might want to rethrow or handle specific cases
                throw;
            }
        }
    }
    public void EnsureNextMapMessageFileExists(string filePath)
    {
        if (!File.Exists(filePath))
        {
            var jsonData = new
            {
                content = "Next map: ",
                embeds = new[]
                {
                    new
                    {
                        image = new
                        {
                            url = "https://example.com/folder/with/mapimages/"
                        }
                    }
                }
            };

            var options = new JsonSerializerOptions { WriteIndented = true };
            string jsonString = JsonSerializer.Serialize(jsonData, options);
            File.WriteAllTextAsync(filePath, jsonString);
        }
    }
    public void InitGameRules()
    {
        CCSGameRulesProxy? gameRulesProxy;
        try
        {
            gameRulesProxy = CounterStrikeSharp.API.Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        }
        catch (System.Exception)
        {
            return;
        }
        if (gameRulesProxy != null)
            gameRules = gameRulesProxy.GameRules;
    }
}
public class WASDMenu
{
    public WASDMenu(MapChooser plugin)
    {
        _plugin = plugin;
        Localizer = _plugin.Localizer;
        manager = new(_plugin);
    }
    private MapChooser _plugin;
    public WasdManager manager;
    public static IStringLocalizer? Localizer = null;
    public static readonly Dictionary<int, WasdMenuPlayer> Players = new();
    private static readonly ConcurrentDictionary<int, (PlayerButtons Button, DateTime LastPress, int RepeatCount)> ButtonHoldState = new();
    private const float InitialDelay = 0.5f;
    private const float RepeatDelay = 0.1f;
    private bool tickAttached;
    private bool inTick;
    private readonly Dictionary<int, PlayerButtons> newButtons = new();
    private PlayerButtons scrollUp;
    private PlayerButtons scrollDown;
    private PlayerButtons choose;
    private PlayerButtons back;
    private PlayerButtons exit;
    public void ReadButtons()
    {
        if (ButtonMapping.TryGetValue(_plugin.Config.MenuSettings.ScrollUp, out var scrollUpButton))
            scrollUp = scrollUpButton;
        else
            scrollUp = PlayerButtons.Forward;

        if (ButtonMapping.TryGetValue(_plugin.Config.MenuSettings.ScrollDown, out var scrollDownButton))
            scrollDown = scrollDownButton;
        else
            scrollDown = PlayerButtons.Back;

        if (ButtonMapping.TryGetValue(_plugin.Config.MenuSettings.Choose, out var chooseButton))
            choose = chooseButton;
        else
            choose = PlayerButtons.Use;

        if (ButtonMapping.TryGetValue(_plugin.Config.MenuSettings.Back, out var backButton))
            back = backButton;
        else
            back = PlayerButtons.Moveleft;

        if (ButtonMapping.TryGetValue(_plugin.Config.MenuSettings.Exit, out var exitButton))
            exit = exitButton;
        else
            exit = PlayerButtons.Reload;
    }
    public void Load(bool hotReload)
    {
        //        var wasdMenuManager = new WasdManager();

        _plugin.RegisterEventHandler<EventPlayerActivate>((@event, info) =>
        {
            if (@event.Userid != null && @event.Userid.IsValid && !@event.Userid.IsBot && !@event.Userid.IsHLTV)
            {
                Players[@event.Userid.Slot] = new WasdMenuPlayer(_plugin)
                {
                    player = @event.Userid,
                    Buttons = @event.Userid.Buttons,
                    Localizer = _plugin._localizer
                };
                Players[@event.Userid.Slot].UpdateLocalization();
            }
            return HookResult.Continue;
        });
        _plugin.RegisterEventHandler<EventPlayerDisconnect>((@event, info) =>
        {
            if (@event.Userid != null) Forget(@event.Userid.Slot);
            return HookResult.Continue;
        });


        if (hotReload)
        {
            foreach (var pl in Utilities.GetPlayers())
            {
                if (pl != null && pl.IsValid && !pl.IsBot && !pl.IsHLTV)
                {
                    Players[pl.Slot] = new WasdMenuPlayer(_plugin)
                    {
                        player = pl,
                        Buttons = pl.Buttons
                    };
                    Players[pl.Slot].UpdateLocalization();
                }
            }
        }
    }
    public void Unload(bool hotReload)
    {
        CloseAll();
        if (tickAttached)
            _plugin.RemoveListener<Listeners.OnTick>(OnTick);
        tickAttached = false;
        Players.Clear();
    }

    internal void CloseAll()
    {
        foreach (var player in Players.Values.ToArray())
            if (player.MainMenu != null)
                player.OpenMainMenu(null);
        SyncTick();
    }

    internal void Forget(int slot)
    {
        Players.Remove(slot);
        ClearButtons(slot);
        SyncTick();
    }

    internal void SeedButtons(CCSPlayerController player)
    {
        var buttons = player.Buttons;
        newButtons[player.Slot] = buttons;
        ButtonHoldState[player.Slot] = (buttons, DateTime.UtcNow, 0);
    }

    internal void ClearButtons(int slot)
    {
        ButtonHoldState.TryRemove(slot, out _);
        newButtons.Remove(slot);
    }

    internal void SyncTick()
    {
        if (inTick)
            return;
        bool needed = _plugin.Panorama.HasKeyboard || Players.Values.Any(player => player.MainMenu != null);
        if (needed == tickAttached)
            return;
        tickAttached = needed;
        if (needed)
            _plugin.RegisterListener<Listeners.OnTick>(OnTick);
        else
            _plugin.RemoveListener<Listeners.OnTick>(OnTick);
    }
    public void UpdatePlayersCenterHtml()
    {
        foreach (var player in Players.Values)
        {
            player.RefreshOptions();
        }
        _plugin.Panorama.RefreshBuiltIn();
    }
    public void OnTick()
    {
        inTick = true;
        try
        {
            DateTime now = DateTime.UtcNow;
            foreach (var player in Players.Values.Where(p => p.MainMenu != null).ToArray())
            {
                if (player.player is not { IsValid: true } controller)
                    continue;

                PlayerButtons current = controller.Buttons;
                if (ReadButton(controller.Slot, current, now, out var repeat))
                    HandleButton(player, current, repeat);
                player.Buttons = current;
                player.PresentCenterHtml(now);
            }

            foreach (var player in _plugin.Panorama.KeyboardPlayers.ToArray())
            {
                var current = player.Buttons;
                var previous = newButtons.GetValueOrDefault(player.Slot);
                newButtons[player.Slot] = current;
                if (!ReadButton(player.Slot, current, now, out int repeat))
                    continue;
                var pressed = repeat == 0 ? current & ~previous : current;
                if ((pressed & scrollUp) != 0)
                    _plugin.Panorama.Key(player, "up");
                else if ((pressed & scrollDown) != 0)
                    _plugin.Panorama.Key(player, "down");
                else if ((pressed & choose) != 0 && repeat == 0)
                    _plugin.Panorama.Key(player, "select");
                else if ((pressed & back) != 0 && repeat == 0)
                    _plugin.Panorama.Key(player, "back");
                else if ((pressed & exit) != 0)
                    _plugin.Panorama.Key(player, "close");
            }
        }
        finally
        {
            inTick = false;
            if (!_plugin.Panorama.HasKeyboard && !Players.Values.Any(player => player.MainMenu != null))
                Server.NextFrame(SyncTick);
        }
    }

    private static bool ReadButton(int slot, PlayerButtons current, DateTime now, out int repeat)
    {
        repeat = 0;
        if (current == 0)
        {
            ButtonHoldState.TryRemove(slot, out _);
            return false;
        }
        if (!ButtonHoldState.TryGetValue(slot, out var holdState) || holdState.Button != current)
        {
            ButtonHoldState[slot] = (current, now, 0);
            return true;
        }
        double seconds = (now - holdState.LastPress).TotalSeconds;
        if (seconds < InitialDelay)
            return false;
        repeat = (int)((seconds - InitialDelay) / RepeatDelay);
        if (repeat <= holdState.RepeatCount)
            return false;
        ButtonHoldState[slot] = (current, holdState.LastPress, repeat);
        return true;
    }
    private void HandleButton(WasdMenuPlayer player, PlayerButtons button, int repeat = 0)
    {
        if ((button & scrollUp) != 0 && ((player.Buttons & scrollUp) == 0 || repeat > 0))
        {
            player.ScrollUp();
        }
        else if ((button & scrollDown) != 0 && ((player.Buttons & scrollDown) == 0 || repeat > 0))
        {
            player.ScrollDown();
        }
        else if ((button & choose) != 0 && ((player.Buttons & choose) == 0 || repeat > 0))
        {
            player.Choose();
        }
        else if ((button & back) != 0 && ((player.Buttons & back) == 0 || repeat > 0))
        {
            player.CloseSubMenu();
        }
        else if ((button & exit) != 0 && ((player.Buttons & exit) == 0 || repeat > 0))
        {
            player.OpenMainMenu(null);
        }
    }
    public static readonly Dictionary<string, PlayerButtons> ButtonMapping = new()
    {
        { "Alt1", PlayerButtons.Alt1 },
        { "Alt2", PlayerButtons.Alt2 },
        { "Attack", PlayerButtons.Attack },
        { "Attack2", PlayerButtons.Attack2 },
        { "Attack3", PlayerButtons.Attack3 },
        { "Bullrush", PlayerButtons.Bullrush },
        { "Cancel", PlayerButtons.Cancel },
        { "Duck", PlayerButtons.Duck },
        { "Grenade1", PlayerButtons.Grenade1 },
        { "Grenade2", PlayerButtons.Grenade2 },
        { "Space", PlayerButtons.Jump },
        { "Left", PlayerButtons.Left },
        { "W", PlayerButtons.Forward },
        { "A", PlayerButtons.Moveleft },
        { "S", PlayerButtons.Back },
        { "D", PlayerButtons.Moveright },
        { "E", PlayerButtons.Use },
        { "R", PlayerButtons.Reload },
        { "F", (PlayerButtons)0x800000000 },
        { "Shift", PlayerButtons.Speed },
        { "Right", PlayerButtons.Right },
        { "Run", PlayerButtons.Run },
        { "Walk", PlayerButtons.Walk },
        { "Weapon1", PlayerButtons.Weapon1 },
        { "Weapon2", PlayerButtons.Weapon2 },
        { "Zoom", PlayerButtons.Zoom },
        { "Tab", (PlayerButtons)8589934592 }
    };
}
public class MCConfig : BasePluginConfig
{
    [JsonPropertyName("VoteSettings")]
    public VoteSettings VoteSettings { get; set; } = new VoteSettings();

    [JsonPropertyName("RTVSettings")]
    public RTVSettings RTVSettings { get; set; } = new RTVSettings();

    [JsonPropertyName("WinDrawSettings")]
    public WinDrawSettings WinDrawSettings { get; set; } = new WinDrawSettings();

    [JsonPropertyName("TimeLimitSettings")]
    public TimeLimitSettings TimeLimitSettings { get; set; } = new TimeLimitSettings();

    [JsonPropertyName("PoolVoteSettings")]
    public PoolVoteSettings PoolVoteSettings { get; set; } = new PoolVoteSettings();

    [JsonPropertyName("DiscordSettings")]
    public DiscordSettings DiscordSettings { get; set; } = new DiscordSettings();

    [JsonPropertyName("MenuSettings")]
    public WASDMenuSettings MenuSettings { get; set; } = new WASDMenuSettings();

    [JsonPropertyName("OtherSettings")]
    public OtherSettings OtherSettings { get; set; } = new OtherSettings();
}
public class VoteSettings
{
    [JsonPropertyName("RememberPlayedMaps")]
    public int RememberPlayedMaps { get; set; } = 3;

    /* Number of maps to remember that were nominated, so they can't be nominated again for this number of maps. 0 = disabled */
    [JsonPropertyName("RememberNominatedMaps")]
    public int RememberNominatedMaps { get; set; } = 0;

    /* Number of maps in vote for players  */
    [JsonPropertyName("MapsInVote")]
    public int MapsInVote { get; set; } = 5;

    /* Percent of players to win a vote. 0.6 - 60%. Spectators without a vote do not counts*/
    [JsonPropertyName("VotesToWin")]
    public double VotesToWin { get; set; } = 0.6;

    [JsonPropertyName("AllowNominate")]
    public bool AllowNominate { get; set; } = true;

    /* Nominations menu mode: "wasd", "chat", or "both" */
    [JsonPropertyName("NominationsMenuMode")]
    public string NominationsMenuMode { get; set; } = "";

    /* End of map vote menu mode: "wasd", "chat", or "both" */
    [JsonPropertyName("EndMapVoteMenuMode")]
    public string EndMapVoteMenuMode { get; set; } = "";

    /* Yes/No Vote (to change map or not) in Panorama menu */
    public bool? YesNoCS2NativeVote { get; set; }
    public bool EndMapVoteKeepPanorama { get; set; }

    [JsonPropertyName("YesNoVotePanorama")]
    public bool YesNoVotePanorama { get; set; } = true;

    /* Panorama SFUI string for Yes/No vote */
    [JsonPropertyName("PanoramaSFUIString")]
    public string PanoramaSFUIString { get; set; } = "#SFUI_Vote_None";

    /* Time in seconds to wait while players make their choice */
    [JsonPropertyName("VotingTime")]
    public int VotingTime { get; set; } = 25;

    /* Add Extend Map option to vote */
    [JsonPropertyName("ExtendMapInVote")]
    public bool ExtendMapInVote { get; set; } = false;

    /* time to Extend Map */
    [JsonPropertyName("ExtendMapTimeMinutes")]
    public int ExtendMapTimeMinutes { get; set; } = 10;

    /* Maximum number of times the map can be extended. 0 = unlimited */
    [JsonPropertyName("MaxExtendMapCount")]
    public int MaxExtendMapCount { get; set; } = 0;

    /* Plugin will Change the Map after the vote which called by external plugin. */
    [JsonPropertyName("ChangeMapAfterVote")]
    public bool ChangeMapAfterVote { get; set; } = false;

    /* Set false to prevent votes by Spectators. */
    [JsonPropertyName("SpectatorsCanVote")]
    public bool SpectatorsCanVote { get; set; } = true;

    /* Set true to include as the first line in the vote - NoVote to prevent accidental voting. */
    [JsonPropertyName("IncludeNoVote")]
    public bool IncludeNoVote { get; set; } = false;
}
public class RTVSettings
{
    [JsonPropertyName("AllowRTV")]
    public bool AllowRTV { get; set; } = true;

    /* Time (in seconds) before first RTV can be held. */
    [JsonPropertyName("RTVDelayFromStart")]
    public int RTVDelayFromStart { get; set; } = 90;

    /* Time (in seconds) after a failed RTV before another can be held. */
    [JsonPropertyName("IntervalBetweenRTV")]
    public int IntervalBetweenRTV { get; set; } = 120;

    /* Prevent RTV after some number of rounds played to allow leaders to finish the game. */
    [JsonPropertyName("NoRTVafterRoundsPlayed")]
    public int NoRTVafterRoundsPlayed { get; set; } = 0;
}
public class PoolVoteSettings
{
    [JsonPropertyName("Enable")]
    public bool Enable { get; set; } = false;

    /* Default pool name. If empty or not found, the first pool is used. */
    [JsonPropertyName("DefaultPool")]
    public string DefaultPool { get; set; } = "";

    /* Time (in seconds) before first pool vote can be held. */
    [JsonPropertyName("DelayFromStart")]
    public int DelayFromStart { get; set; } = 90;

    /* Time (in seconds) after a failed pool vote before another can be held. */
    [JsonPropertyName("IntervalBetweenVotes")]
    public int IntervalBetweenVotes { get; set; } = 120;

    /* Percent of players to start a pool vote. If 0, VoteSettings.VotesToWin is used. */
    [JsonPropertyName("VotesToWin")]
    public double VotesToWin { get; set; } = 0.0;

    /* Time in seconds to vote for a pool. */
    [JsonPropertyName("VotingTime")]
    public int VotingTime { get; set; } = 20;

    /* Block pool vote X seconds before map vote starts (TimeLimit mode only). */
    [JsonPropertyName("BlockBeforeMapVoteSeconds")]
    public int BlockBeforeMapVoteSeconds { get; set; } = 30;

    /* Block pool vote X rounds before map vote starts (RoundWins mode only). */
    [JsonPropertyName("BlockBeforeMapVoteRounds")]
    public int BlockBeforeMapVoteRounds { get; set; } = 1;

    /* Pool vote menu mode: "wasd", "chat", or "both" */
    [JsonPropertyName("MenuMode")]
    public string MenuMode { get; set; } = "";
}
public class WinDrawSettings
{
    /* Set True if Vote start depends on number of Round Wins by CT or T  */
    [JsonPropertyName("VoteDependsOnRoundWins")]
    public bool VoteDependsOnRoundWins { get; set; } = false;

    /* Number of rounds before the game end to start a vote, usually 1. 0 does not work :( */
    [JsonPropertyName("TriggerRoundsBeforeEnd")]
    public int TriggerRoundsBeforeEnd { get; set; } = 1;

    /* Vote triggered in number of rounds before the game end executed on RoundStart if true and RoundEnd if false */
    [JsonPropertyName("TriggerRoundsBeforeEndVoteAtRoundStart")]
    public bool TriggerRoundsBeforeEndVoteAtRoundStart { get; set; } = true;

    /* Seconds from Round Start to trigger the Vote */
    [JsonPropertyName("TriggerVoteAtRoundStartSecondsFromStart")]
    public int TriggerVoteAtRoundStartSecondsFromStart { get; set; } = 0;

    /* Plugin will Change to Map voted before, after the win or draw event */
    [JsonPropertyName("ChangeMapAfterWinDraw")]
    public bool ChangeMapAfterWinDraw { get; set; } = false;
}
public class TimeLimitSettings
{
    /* Set True if Vote start depends on Game Time Limit (cvar: mp_timelimit)  */
    [JsonPropertyName("VoteDependsOnTimeLimit")]
    public bool VoteDependsOnTimeLimit { get; set; } = false;

    /* Number of seconds before the end to run the vote */
    [JsonPropertyName("TriggerSecondsBeforeEnd")]
    public int TriggerSecondsBeforeEnd { get; set; } = 35;

    /* Plugin will Change the Map after the Time Limit.  */
    [JsonPropertyName("ChangeMapAfterTimeLimit")]
    public bool ChangeMapAfterTimeLimit { get; set; } = false;

    /* Start the vote in the next round after the trigger happened*/
    [JsonPropertyName("VoteNextRoundStartAfterTrigger")]
    public bool VoteNextRoundStartAfterTrigger { get; set; } = false;

    /* Start the vote in the round end after the trigger happened*/
    [JsonPropertyName("VoteRoundEndAfterTrigger")]
    public bool VoteRoundEndAfterTrigger { get; set; } = false;

    /* Time to extend time limit to finish the round. It can be extended two times only */
    [JsonPropertyName("MinutesExtendTimeLimitToRoundEnd")]
    public int MinutesExtendTimeLimitToRoundEnd { get; set; } = 3;
}
public class DiscordSettings
{
    /* Discord webhook link to logging map change*/
    [JsonPropertyName("DiscordWebhook")]
    public string DiscordWebhook { get; set; } = "";

    /* Send message at map start*/
    [JsonPropertyName("DiscordMessageMapStart")]
    public bool DiscordMessageMapStart { get; set; } = true;

    /* Send message after Vote */
    [JsonPropertyName("DiscordMessageAfterVote")]
    public bool DiscordMessageAfterVote { get; set; } = false;
    /* Extension of map pictures: jpg, png, etc.*/
    [JsonPropertyName("PictureExtension")]
    public string PictureExtension { get; set; } = "jpg";
}
public class WASDMenuSettings
{
    public bool EnableNewPanorama { get; set; }
    public string MapChooserAdminMenu { get; set; } = "";
    public string PanoramaControlMode { get; set; } = "wasd";

    internal MapChooserAPI.PanoramaControlMode GetPanoramaControlMode() => PanoramaControlMode?.Trim().ToLowerInvariant() switch
    {
        "mouse" => MapChooserAPI.PanoramaControlMode.Mouse,
        "both" => MapChooserAPI.PanoramaControlMode.Both,
        _ => MapChooserAPI.PanoramaControlMode.Wasd
    };
    /* Display Votes count in menu  */
    [JsonPropertyName("DisplayVotesCount")]
    public bool DisplayVotesCount { get; set; } = true;

    [JsonPropertyName("ShowMapThumbnails")]
    public bool ShowMapThumbnails { get; set; }

    [JsonPropertyName("AdminChangeMapMenuMode")]
    public string AdminChangeMapMenuMode { get; set; } = "wasd";

    [JsonPropertyName("AdminSetNextMapMenuMode")]
    public string AdminSetNextMapMenuMode { get; set; } = "wasd";

    [JsonPropertyName("AdminManualMapVoteMenuMode")]
    public string AdminManualMapVoteMenuMode { get; set; } = "wasd";

    /* Play sound effects in menu: open, scroll, select  */
    [JsonPropertyName("SoundInMenu")]
    public bool SoundInMenu { get; set; } = true;
    /* Freeze player when his menu is opened because navigatin in menu use standard moving buttons  */
    [JsonPropertyName("FreezePlayerInMenu")]
    public bool FreezePlayerInMenu { get; set; } = false;
    /* Freeze player when his menu is opened because navigatin in menu use standard moving buttons  */
    [JsonPropertyName("FreezeAdminInMenu")]
    public bool FreezeAdminInMenu { get; set; } = true;
    /* Mode of Freeze player in menu: 1 - use MOVETYPE_OBSOLETE, 2 - MOVETYPE_NONE, 3 - MOVETYPE_INVALID */
    [JsonPropertyName("FreezeMode")]
    public int FreezeMode { get; set; } = 1;
    [JsonPropertyName("ScrollUp")]
    public string ScrollUp { get; set; } = "W";
    [JsonPropertyName("ScrollDown")]
    public string ScrollDown { get; set; } = "S";
    [JsonPropertyName("Choose")]
    public string Choose { get; set; } = "E";
    [JsonPropertyName("Back")]
    public string Back { get; set; } = "A";
    [JsonPropertyName("Exit")]
    public string Exit { get; set; } = "R";
}
public class OtherSettings
{
    /* Print Player's choice to other players in Chat.  */
    [JsonPropertyName("PrintPlayersChoiceInChat")]
    public bool PrintPlayersChoiceInChat { get; set; } = true;
    /* Print NextMap command result for all players.  */
    [JsonPropertyName("PrintNextMapForAll")]
    public bool PrintNextMapForAll { get; set; } = false;

    /* Delay before Plugin will Change the Map after the events: Win/Draw event (ChangeMapAfterWinDraw); Vote ended (ChangeMapAfterVote) */
    [JsonPropertyName("DelayBeforeChangeSeconds")]
    public int DelayBeforeChangeSeconds { get; set; } = 20;

    /* Sound when vote start */
    [JsonPropertyName("VoteStartSound")]
    public string VoteStartSound { get; set; } = "sounds/vo/announcer/cs2_classic/felix_broken_fang_pick_1_map_tk01.wav";

    /* Change map to random after the server restart */
    [JsonPropertyName("RandomMapOnStart")]
    public bool RandomMapOnStart { get; set; } = true;

    /* Delay in seconds before random map load after the server restart */
    [JsonPropertyName("RandomMapOnStartDelay")]
    public int RandomMapOnStartDelay { get; set; } = 40;

    /* Change map to random after the last player disconnected */
    [JsonPropertyName("LastDisconnectedChangeMap")]
    public bool LastDisconnectedChangeMap { get; set; } = true;

    /* Check if problems with Workshop map  in collection (if it doesn't exists, server default map will be loaded, so plugin change to a random map) */
    [JsonPropertyName("WorkshopMapProblemCheck")]
    public bool WorkshopMapProblemCheck { get; set; } = true;

    /* Execute server command to stop tv record before the map change */
    [JsonPropertyName("TvStopRecord")]
    public bool TvStopRecord { get; set; } = false;

    /* Default Map weight value if not set in map file */
    [JsonPropertyName("DefaultMapWeight")]
    public int DefaultMapWeight { get; set; } = 1;

    /* Max players (including spectators) to use LowPlayerMaps */
    [JsonPropertyName("LowPlayerMaxPlayers")]
    public int LowPlayerMaxPlayers { get; set; } = 8;

    /* Maps used when player count is <= LowPlayerMaxPlayers */
    [JsonPropertyName("LowPlayerMaps")]
    public Dictionary<string, MapInfo> LowPlayerMaps { get; set; } = new Dictionary<string, MapInfo>();
}
public enum SSMC_ChangeMapTime
{
    ChangeMapTime_Now = 0,
    ChangeMapTime_RoundEnd,
    ChangeMapTime_MapEnd,
};
public class MapInfo
{
    [JsonPropertyName("ws")]
    public bool WS { get; set; } = false;
    [JsonPropertyName("display")]
    public string Display { get; set; } = "";
    [JsonPropertyName("mapid")]
    public string MapId { get; init; } = "";
    [JsonPropertyName("minplayers")]
    public int MinPlayers { get; set; } = 0;
    [JsonPropertyName("maxplayers")]
    public int MaxPlayers { get; set; } = 0;
    [JsonPropertyName("weight")]
    public int Weight { get; set; } = -1;
}
public class Player
{
    public Player()
    {
        ProposedMaps = "";
        VotedRtv = false;
        SeenRtv = false;
        VotedPoolVote = false;
        SeenPoolVote = false;
        selectedMaps = [];
        putInServer = false;
    }
    public bool putInServer { get; set; } = false;
    public string ProposedMaps { get; set; } = "";
    public bool VotedRtv { get; set; } = false;
    public bool SeenRtv { get; set; } = false;
    public bool VotedPoolVote { get; set; } = false;
    public bool SeenPoolVote { get; set; } = false;
    public List<string> selectedMaps { get; set; } = [];
    public bool HasProposedMaps()
    {
        return !string.IsNullOrEmpty(ProposedMaps);
    }
    public Timer? ActivateMenu { get; set; }
    public int TimerCounts { get; set; } = 0;
}
public class MaxRoundsManager
{
    public MaxRoundsManager(MapChooser plugin)
    {
        Plugin = plugin;
        MaxRoundsValue = -1;
        CanClinch = true;
    }
    MapChooser Plugin;
    private int CTWins = 0;
    private int TWins = 0;
    public bool MaxRoundsVoted = false;
    public int MaxRoundsValue;
    public bool CanClinch;
    public bool UnlimitedRounds => MaxRoundsValue <= 0;
    public bool LastBeforeHalf = false;
    public bool WarmupRunning
    {
        get
        {
            if (Plugin.gameRules == null)
            {
                Plugin.InitGameRules();
            }
            if (Plugin.gameRules != null)
                return Plugin.gameRules.WarmupPeriod;
            return false;
        }
    }
    public void InitialiseMap()
    {
        UpdateMaxRoundsValue();

        var CvarCanClinch = ConVar.Find("mp_match_can_clinch");
        if (CvarCanClinch != null)
        {
            CanClinch = CvarCanClinch.GetPrimitiveValue<bool>();
            //            Plugin.Logger.LogInformation($"On Initialise Map set: CanClinch {(CanClinch ? "true" : "false")}");
        }
        else
        {
            Plugin.Logger.LogInformation($"On Initialise Map cant set: CanClinch because CvarCanClinch is null");
        }
        ClearRounds();
        MaxRoundsVoted = false;
    }
    public void UpdateMaxRoundsValue()
    {
        try
        {
            var CvarMaxRounds = ConVar.Find("mp_maxrounds");
            if (CvarMaxRounds != null)
            {
                MaxRoundsValue = CvarMaxRounds.GetPrimitiveValue<int>();
            }
            else
            {
                Plugin.Logger.LogInformation($"On UpdateMaxRoundsValue cant set: MaxRoundsValue because CvarMaxRounds is null");
            }
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogError($"Can't update MaxRoundsValue: {ex}.");
        }
    }
    public int RemainingRounds
    {
        get
        {
            if (Plugin.gameRules == null)
            {
                Plugin.InitGameRules();
            }
            var played = MaxRoundsValue - (Plugin.gameRules != null ? Plugin.gameRules.TotalRoundsPlayed : 0);
            if (played < 0)
                return 0;
            return played;
        }
    }
    public int RemainingWins
    {
        get
        {
            int remWins = MaxWins - CurrentHighestWins;
            return remWins < 0 ? 0 : remWins;
        }
    }
    public int MaxWins
    {
        get
        {
            if (MaxRoundsValue <= 0)
                return 0;

            if (!CanClinch)
                return MaxRoundsValue;

            return ((int)Math.Floor(MaxRoundsValue / 2M)) + 1;
        }
    }
    public int CurrentHighestWins => CTWins > TWins ? CTWins : TWins;
    public void ClearRounds()
    {
        CTWins = 0;
        TWins = 0;
        LastBeforeHalf = false;
    }
    public void SwapScores()
    {
        var oldCtWins = CTWins;
        CTWins = TWins;
        TWins = oldCtWins;
    }
    public void RoundWin(CsTeam team)
    {
        if (team == CsTeam.CounterTerrorist)
        {
            CTWins++;

        }
        else if (team == CsTeam.Terrorist)
        {
            TWins++;
        }
        Plugin.Logger.LogInformation($"T Wins {TWins}, CTWins {CTWins}");
    }
    public bool CheckMaxRounds()
    {
        Plugin.Logger.LogInformation($"UnlimitedRounds {(UnlimitedRounds ? "true" : "false")}, RemainingRounds {RemainingRounds}, RemainingWins {RemainingWins}");
        if (!Plugin.Config.WinDrawSettings.VoteDependsOnRoundWins || UnlimitedRounds || MaxRoundsVoted)
        {
            return false;
        }

        if (RemainingRounds <= Plugin.Config.WinDrawSettings.TriggerRoundsBeforeEnd)
            return true;

        return CanClinch && (RemainingWins <= Plugin.Config.WinDrawSettings.TriggerRoundsBeforeEnd);
    }
    public void CheckConfig()
    {
        if (Plugin.Config.WinDrawSettings.VoteDependsOnRoundWins)
        {
            if (Plugin.Config.VoteSettings.ChangeMapAfterVote)
            {
                Plugin.Logger.LogError("VoteDependsOnRoundWins will not work because ChangeMapAfterVote set true");
            }
            if (MaxRoundsValue < 2)
            {
                Plugin.Logger.LogError($"VoteDependsOnRoundWins set true, but cvar mp_maxrounds set less than 2. Plugin can't work correctly with these settings.");
            }
        }
    }
}
public class WebhookService
{
    MapChooser Plugin;
    private readonly HttpClient httpClient;

    public WebhookService(MapChooser plugin)
    {
        Plugin = plugin;
        httpClient = new HttpClient();
    }

    public async Task SendWebhookMessage(string mapName, string mapDisplayName)
    {
        if (string.IsNullOrWhiteSpace(mapName))
        {
            Plugin.Logger.LogError("SendWebhookMessage called with empty Message");
            return;
        }

        try
        {
            var jsonstring = await UpdateJsonWithMapInfo(mapName, mapDisplayName);
            var content = new StringContent(jsonstring, Encoding.UTF8, "application/json");

            // Configure cancellation token if needed (e.g., with a timeout)
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var response = await httpClient.PostAsync(Plugin.Config.DiscordSettings.DiscordWebhook, content, cts.Token);

                // Ensure a successful status code
                response.EnsureSuccessStatusCode();
            }
        }
        catch (HttpRequestException ex)
        {
            // Log and handle network-related errors
            Console.WriteLine($"HttpRequestException occurred: {ex.Message}");
            Server.NextFrame(() =>
            {
                Plugin.Logger.LogError($"SendWebhookMessage: HttpRequestException occurred: {ex.Message}");
            });
        }
        catch (TaskCanceledException ex)
        {
            // Handle request timeout scenarios
            Console.WriteLine($"Request timed out: {ex.Message}");
            Server.NextFrame(() =>
            {
                Plugin.Logger.LogError($"SendWebhookMessage: Request timed out: {ex.Message}");
            });
        }
        catch (Exception ex)
        {
            // Catch all other exceptions
            Console.WriteLine($"An error occurred: {ex.Message}");
            Server.NextFrame(() =>
            {
                Plugin.Logger.LogError($"SendWebhookMessage: An error occurred: {ex.Message}");
            });
        }
    }
    public async Task<string> UpdateJsonWithMapInfo(string mapName, string mapDisplayName)
    {
        // Read the existing JSON file
        string jsonString = await File.ReadAllTextAsync(Plugin.WebhookNextMapMessagePath);
        using (var jsonDoc = JsonDocument.Parse(jsonString))
        {
            var root = jsonDoc.RootElement.Clone();
            var newcontent = root.GetProperty("content").GetString() + " " + mapDisplayName;

            var embeds = root.GetProperty("embeds").EnumerateArray().ToArray();
            var embed = embeds[0].Clone();
            var imageUrl = embed.GetProperty("image").GetProperty("url").GetString();
            imageUrl = imageUrl + mapName + "." + Plugin.Config.DiscordSettings.PictureExtension;

            // Construct new JSON object
            var updatedJson = new
            {
                content = newcontent,
                embeds = new[]
                {
                    new
                    {
                        image = new
                        {
                            url = imageUrl
                        }
                    }
                }
            };

            //            var options = new JsonSerializerOptions { WriteIndented = true };
            return JsonSerializer.Serialize(updatedJson);
        }
    }
}
public class ManagedTimer
{
    private Timer? _timer;
    public bool IsRunning { get; private set; }
    public string Name { get; }
    private MapChooser _plugin;
    public DateTime StartTime;
    public DateTime EndTime;
    private Action? Callback;
    public ManagedTimer(string name, MapChooser plugin)
    {
        Name = name;
        IsRunning = false;
        _plugin = plugin;
    }
    public void Start(float durationInSeconds, Action callback, TimerFlags flags)
    {
        Stop(); // Ensure any existing timer is stopped
        Callback = callback;
        StartTime = DateTime.Now;
        EndTime = StartTime.AddSeconds(durationInSeconds);
        _timer = new Timer(durationInSeconds, () =>
        {
            IsRunning = false;
            try
            {
                callback.Invoke();
            }
            catch (Exception ex)
            {
                Server.NextFrame(() =>
                {
                    _plugin.Logger.LogError($"Timer {Name} callback failed: {ex.Message}");
                });
            }
        }, flags);
        if (_timer == null)
        {
            _plugin.Logger.LogError($"Errorin start of the Timer '{Name}' with duration {durationInSeconds} seconds.");
        }
        else
        {
            IsRunning = true;
            _plugin.Logger.LogInformation($"Timer '{Name}' started with duration {durationInSeconds} seconds.");
        }
    }
    public void Force()
    {
        if (Callback != null)
        {
            try
            {
                Callback.Invoke();
            }
            catch (Exception ex)
            {
                Server.NextFrame(() =>
                {
                    _plugin.Logger.LogError($"Timer {Name} force callback failed: {ex.Message}");
                });
            }
        }
        if (_timer != null)
        {
            try
            {
                _timer.Kill();
            }
            catch (Exception ex)
            {
                Server.NextFrame(() =>
                {
                    _plugin.Logger.LogError($"Timer {Name} force kill failed: {ex.Message}");
                });
            }
        }
        _timer = null;
        IsRunning = false;
        _plugin.Logger.LogInformation($"Force to stop Timer '{Name}'.");
    }
    public void Stop()
    {
        if (_timer != null)
        {
            _timer.Kill();
            _timer = null;
            IsRunning = false;
            _plugin.Logger.LogInformation($"Timer '{Name}' stopped.");
        }
    }
}
public class TimerManager2
{
    private readonly Dictionary<string, ManagedTimer> _timers = new();
    private MapChooser _plugin;
    public TimerManager2(MapChooser plugin)
    {
        _plugin = plugin;
    }
    public void StartTimer(string name, float durationInSeconds, Action callback, TimerFlags flags)
    {
        if (_timers.ContainsKey(name))
        {
            _timers[name].Stop(); // Stop any existing timer with the same name
        }

        var timer = new ManagedTimer(name, _plugin);
        timer.Start(durationInSeconds, callback, flags);
        _timers[name] = timer;
    }
    public void StopTimer(string name)
    {
        if (_timers.TryGetValue(name, out var timer))
        {
            timer.Stop();
            _timers.Remove(name);
        }
        else
        {
            _plugin.Logger.LogInformation($"No timer found with name '{name}' to stop.");
        }
    }
    public bool IsTimerRunning(string name)
    {
        return _timers.TryGetValue(name, out var timer) && timer.IsRunning;
    }
    public void LogAllTimers()
    {
        if (_timers.Count == 0)
        {
            return;
        }

        var timeCheck = DateTime.Now;
        foreach (var timer in _timers.Values)
        {
            if (timer.IsRunning)
            {
                if (timer.EndTime < timeCheck)
                {
                    _plugin.Logger.LogError($"Timer {timer.Name} works longer than its time :(");
                    timer.Force();
                }
            }
        }
    }
}
public class MCCoreAPI : MCIAPI
{
    private MapChooser _mapChooser;
    public MCCoreAPI(MapChooser mapChooser)
    {
        _mapChooser = mapChooser;
    }
    public bool GGMC_IsVoteInProgress()
    {
        return _mapChooser.IsVoteInProgress;
    }
    public bool GGMC_IsPlayerActiveMenu(int slot)
    {
        if (_mapChooser.Panorama.Enabled && slot >= 0 && slot < Server.MaxPlayers &&
            Utilities.GetPlayerFromSlot(slot) is { IsValid: true } controller)
            return _mapChooser.Panorama.Busy(controller);
        bool result = false;
        if (WASDMenu.Players.TryGetValue(slot, out var player))
        {
            result = player.ActiveMenu;
        }
        return result;
    }
    public event Action? CanVoteEvent;
    public void RaiseCanVoteEvent()
    {
        CanVoteEvent?.Invoke();
    }
    public void UpdateMapWeights(Dictionary<string, int> newWeights)
    {
        Console.WriteLine($"**************[GGMC] Updated weight called.");
        foreach (var entry in newWeights)
        {
            string mapName = entry.Key;
            int newWeight = entry.Value;

            // Check if the map exists in the dictionary
            if (_mapChooser.Maps_from_List.ContainsKey(mapName))
            {
                // Check if the weight needs to be updated (assuming you only want to update unset or zero weights)
                if (_mapChooser.Maps_from_List[mapName].Weight == -1)
                {
                    _mapChooser.Maps_from_List[mapName].Weight = newWeight;
                    //                    Console.WriteLine($"**************[GGMC] Updated weight for {mapName} to {newWeight}.");
                }
            }
        }
    }
}
