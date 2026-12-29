using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Config;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using TagsApi;
using static UmbrellaTags.TagExtensions;
using static TagsApi.Tags;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace UmbrellaTags;

// 369 = .NET10
[MinimumApiVersion(369)]
public class UmbrellaTagsPlugin : BasePlugin
{
    public override string ModuleName => "Umbrella Tags";
    public override string ModuleVersion => "1.0.2";
    public override string ModuleAuthor => "Ayrton09, schwarper, Marchand";
    public override string ModuleDescription => "Scoreboard and chat tags by SteamID, admin group or permission. Based on cs2-tags.";

    internal static readonly ConcurrentDictionary<ulong, Tag> PlayerTagsList = new();
    // Attribute types set through ITagApi, kept across tag refreshes until ResetAttribute or disconnect
    internal static readonly ConcurrentDictionary<ulong, TagType> PlayerTagOverrides = new();
    // A fresh instance per Load: consumers that compare the capability by reference (UmbrellaRanked)
    // see a reload as a new API, and a reloaded plugin never republishes an object whose subscribers were cleared
    internal static TagsAPI Api { get; private set; } = new();
    private static UmbrellaTagsPlugin? _instance;
    internal static UmbrellaTagsPlugin Instance
    {
        get => _instance ?? throw new InvalidOperationException("UmbrellaTagsPlugin.Instance accessed before Load() completed.");
        private set => _instance = value;
    }
    public Config Config { get; private set; } = new();

    private readonly List<string> _tagsReloadCommands = [];
    private readonly List<string> _visibilityCommands = [];

    // Set at the end of Load, so a refused or failed Load never registers the chat listeners
    private bool _loaded;
    private bool _sayListenersRegistered;

    // SteamIDs of humans dropped by a transient disconnect (map change, reconnect loops) who are
    // expected back. Their tag state is kept. A player who has not returned after one whole map is
    // purged in OnMapEnd, which bounds the state of players who left during the loading screen.
    private readonly HashSet<ulong> _returning = [];
    private readonly HashSet<ulong> _returningLastMap = [];

    // Disconnect reasons that are not real departures: the client comes straight back.
    //   1  NETWORK_DISCONNECT_SHUTDOWN (every human on changelevel)
    //   53 NETWORK_DISCONNECT_RECONNECTION
    //   54 NETWORK_DISCONNECT_LOOPSHUTDOWN
    //   55 NETWORK_DISCONNECT_LOOPDEACTIVATE
    //   56 NETWORK_DISCONNECT_HOST_ENDGAME
    //   57 NETWORK_DISCONNECT_LOOP_LEVELLOAD_ACTIVATE
    //   69 NETWORK_DISCONNECT_SERVER_SHUTDOWN
    private static bool IsTransientDisconnectReason(int reasonCode)
    {
        return reasonCode is 1 or 53 or 54 or 55 or 56 or 57 or 69;
    }

    // Minimum interval between command-triggered reloads. Each reload is a synchronous
    // config file read plus O(players) admin lookups, clan-tag writes and client events.
    private const long ReloadCooldownMs = 2000;
    private long _lastReloadTick = -ReloadCooldownMs;
    private long _lastGroupsReloadTick = -ReloadCooldownMs;

    public override void Load(bool hotReload)
    {
        // Refuse to run next to the original cs2-tags: both would publish tags:api and answer chat twice
        CheckForLegacyInstall();

        // Config first so a bad file fails Load & disposes the attribute event handlers
        ApplyConfig(ReadConfig());

        Instance = this;
        Api = new TagsAPI();
        TagsApiHost.Attach(Api);

        foreach (string command in Config.Commands.TagsReload)
        {
            AddCommand(command, "Tags Reload", Command_Tags_Reload);
            _tagsReloadCommands.Add(command);
        }

        foreach (string command in Config.Commands.Visibility)
        {
            AddCommand(command, "Visibility", Command_Visibility);
            _visibilityCommands.Add(command);
        }

        // The say listeners are registered in OnAllPluginsLoaded, see there
        AddCommandListener("css_admins_reload", Command_Admins_Reloads, HookMode.Pre);
        AddCommandListener("css_groups_reload", Command_Groups_Reload, HookMode.Pre);

        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        RegisterListener<Listeners.OnClientAuthorized>(OnClientAuthorized);

        // Server.MapName is null before the first map, when GetPlayers() would throw
        if (!string.IsNullOrEmpty(Server.MapName))
        {
            // Load can run inside an admin's console command, where the warm-up time (about 0.5 s)
            // would be charged to that admin's netchan. A world update runs outside any client message.
            Server.NextWorldUpdate(WarmUpChatPrint);
            ReloadTags();
        }

        _loaded = true;
    }

    // CounterStrikeSharp calls this after Load on every path (server boot after all plugins loaded,
    // css_plugins load, css_plugins reload and file hot reload), so the chat listeners are always
    // registered after the ones other plugins add in Load. The engine stops at the first say
    // listener that returns Handled or higher, and ours returns Handled for every public message,
    // so a listener registered later (a vote, rank or menu plugin reading "rtv", "rank" or a menu
    // number) would never see the message. The flag keeps the registration to exactly one.
    public override void OnAllPluginsLoaded(bool hotReload)
    {
        if (!_loaded || _sayListenersRegistered)
            return;

        AddCommandListener("say", OnSayCommand, HookMode.Pre);
        AddCommandListener("say_team", OnSayTeamCommand, HookMode.Pre);
        _sayListenersRegistered = true;
    }

    public override void Unload(bool hotReload)
    {
        // First, so nothing later in this method can leave a dead API published
        TagsApiHost.Detach(Api);
        Api.ClearSubscribers();
        _loaded = false;

        foreach (string command in _tagsReloadCommands)
            RemoveCommand(command, Command_Tags_Reload);
        _tagsReloadCommands.Clear();

        foreach (string command in _visibilityCommands)
            RemoveCommand(command, Command_Visibility);
        _visibilityCommands.Clear();

        RemoveCommandListener("css_admins_reload", Command_Admins_Reloads, HookMode.Pre);
        RemoveCommandListener("css_groups_reload", Command_Groups_Reload, HookMode.Pre);
        if (_sayListenersRegistered)
        {
            RemoveCommandListener("say", OnSayCommand, HookMode.Pre);
            RemoveCommandListener("say_team", OnSayTeamCommand, HookMode.Pre);
            _sayListenersRegistered = false;
        }

        RemoveListener<Listeners.OnMapStart>(OnMapStart);
        RemoveListener<Listeners.OnMapEnd>(OnMapEnd);
        RemoveListener<Listeners.OnClientAuthorized>(OnClientAuthorized);

        // Clear only clan tags this plugin wrote, a player's own Steam clan tag stays
        try
        {
            if (!string.IsNullOrEmpty(Server.MapName))
            {
                foreach (CCSPlayerController player in Utilities.GetPlayers())
                {
                    if (player.HasTagIdentity() && PlayerTagsList.TryGetValue(player.SteamID, out Tag? tag) && tag.Visibility && player.Clan == tag.ScoreTag)
                        player.SetScoreTag(string.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Clearing clan tags on unload failed");
        }

        PlayerTagsList.Clear();
        PlayerTagOverrides.Clear();
        _returning.Clear();
        _returningLastMap.Clear();
        _instance = null;
    }

    // The plugins folder CounterStrikeSharp scans (plugins/ under the counterstrikesharp folder)
    private string PluginsRoot()
    {
        string? root = new FileInfo(typeof(ConfigManager).Assembly.Location).Directory?.Parent?.FullName;
        string plugins = root == null ? string.Empty : Path.Combine(root, "plugins");
        return Directory.Exists(plugins) ? plugins : Path.GetFullPath(Path.Combine(ModuleDirectory, ".."));
    }

    // CounterStrikeSharp discovers plugins recursively and skips only plugins/disabled, so look the same way
    private string? FindLegacyDll()
    {
        try
        {
            string root = PluginsRoot();
            string disabled = Path.Combine(root, "disabled") + Path.DirectorySeparatorChar;
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (string path in Directory.EnumerateFiles(root, "cs2-tags.dll", SearchOption.AllDirectories))
            {
                // CounterStrikeSharp loads a dll only when it is named like its folder, so a backup in
                // plugins/cs2-tags-old/ is not a plugin and must not block the load
                string full = Path.GetFullPath(path);
                string? folder = Path.GetFileName(Path.GetDirectoryName(full));
                if (folder != null && string.Equals(folder, "cs2-tags", comparison) && !full.StartsWith(disabled, StringComparison.OrdinalIgnoreCase))
                    return path;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not scan the plugins folder for cs2-tags.dll");
        }

        return null;
    }

    // Throws before anything is registered, so a failed check leaves no listeners or commands behind
    private void CheckForLegacyInstall()
    {
        string? legacyDll = FindLegacyDll();
        if (legacyDll != null)
        {
            const string Message = "Umbrella Tags cannot load while the original cs2-tags plugin is installed. Delete the plugins/cs2-tags folder and restart the server.";
            Logger.LogError("{Message} Found {Path}", Message, Path.GetFullPath(legacyDll));
            throw new InvalidOperationException(Message);
        }

        // Our Unload always detaches, so anything published here belongs to another plugin
        if (TagsApiHost.Current != null)
        {
            const string Message = "Umbrella Tags cannot load because another plugin already provides the tags:api capability (probably cs2-tags). Remove it and restart the server.";
            Logger.LogError("{Message}", Message);
            throw new InvalidOperationException(Message);
        }
    }

    // Returns the number of config warnings, each one is logged
    private int ApplyConfig(Config config)
    {
        List<string> warnings = config.Validate();
        config.Settings.Init();
        config.BuildIndex(warnings);
        Config = config;

        foreach (string warning in warnings)
            Logger.LogWarning("{File}: {Warning}", ConfigFileName, warning);

        return warnings.Count;
    }

    private const string LegacyName = "cs2-tags";
    private bool _legacyConfigWarned;

    // Name of the config file (without folder), used in logs and replies
    private string ConfigFileName => Path.GetFileName(ModuleDirectory) + ".toml";

    private Config ReadConfig()
    {
        string name = Path.GetFileName(ModuleDirectory);
        string configsRoot = Path.Combine(new FileInfo(typeof(ConfigManager).Assembly.Location).Directory!.Parent!.FullName, "configs", "plugins");
        string configDir = Path.Combine(configsRoot, name);
        string tomlPath = Path.Combine(configDir, name + ".toml");

        string legacyDir = Path.Combine(configsRoot, LegacyName);
        string legacyToml = Path.Combine(legacyDir, LegacyName + ".toml");
        string legacyJson = Path.Combine(legacyDir, LegacyName + ".json");
        bool createdNow = false;

        if (File.Exists(tomlPath))
        {
            // Both exist: the new file wins. Say so once per Load, not on every reload
            if (File.Exists(legacyToml) && !_legacyConfigWarned)
            {
                _legacyConfigWarned = true;
                Logger.LogWarning("{Legacy} is ignored, Umbrella Tags reads {New}", legacyToml, tomlPath);
            }
        }
        else if (File.Exists(legacyToml))
        {
            // The original is copied, never moved or deleted
            try
            {
                Directory.CreateDirectory(configDir);
                File.Copy(legacyToml, tomlPath);
                _legacyConfigWarned = true;
                Logger.LogInformation("Copied {Legacy} to {New}. Umbrella Tags reads {New} from now on; the old file is no longer read and can be deleted.", legacyToml, tomlPath, tomlPath);
            }
            catch (Exception) when (File.Exists(tomlPath))
            {
                // Another process created it between the check and the copy, use it
                Logger.LogInformation("{New} was created by another process while copying {Legacy}, using it", tomlPath, legacyToml);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Could not copy {Legacy} to {New}. Copy it by hand to keep your tags.", legacyToml, tomlPath);
                throw new InvalidOperationException($"Could not copy {legacyToml} to {tomlPath}, copy it by hand and reload", ex);
            }
        }
        else
        {
            string examplePath = Path.Combine(ModuleDirectory, name + ".example.toml");
            if (!File.Exists(examplePath))
                throw new FileNotFoundException($"Neither {tomlPath} nor the shipped example {examplePath} exists", tomlPath);

            try
            {
                Directory.CreateDirectory(configDir);
                File.Copy(examplePath, tomlPath);
                createdNow = true;
                Logger.LogInformation("Created {TomlPath} from {ExamplePath}", tomlPath, examplePath);
            }
            catch (Exception) when (File.Exists(tomlPath))
            {
                Logger.LogInformation("{TomlPath} was created by another process while copying the example, using it", tomlPath);
            }
        }

        // json configs were replaced by toml in cs2-tags 1.2.0 and are never migrated
        string jsonPath = Path.Combine(configDir, name + ".json");
        if (File.Exists(jsonPath))
            Logger.LogWarning("{JsonPath} is ignored, Umbrella Tags reads {TomlPath}. The json file can be deleted.", jsonPath, tomlPath);
        else if (createdNow && File.Exists(legacyJson))
        {
            // Only when the new toml was just created from the example: that is the moment a
            // cs2-tags user has a json they expect to be picked up. Not on every start after that.
            Logger.LogWarning("{LegacyJson} is not migrated: json configs are no longer supported. See the README to convert it to {TomlPath}.", legacyJson, tomlPath);
        }

        return ConfigManager.Load<Config>(name);
    }

    private bool TryReloadConfig(out string error, out int warnings)
    {
        Config old = Config;

        try
        {
            warnings = ApplyConfig(ReadConfig());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Reloading {File} failed, the previous config is kept", ConfigFileName);

            string message = ex.Message;
            int newline = message.IndexOf('\n');
            string firstLine = (newline >= 0 ? message[..newline] : message).TrimEnd();
            error = firstLine.Length > 0 ? firstLine : ex.GetType().Name;
            warnings = 0;
            return false;
        }

        if (!old.Commands.TagsReload.SequenceEqual(Config.Commands.TagsReload) || !old.Commands.Visibility.SequenceEqual(Config.Commands.Visibility))
            Logger.LogInformation("[Commands] changes take effect after css_plugins reload \"{Name}\"", ModuleName);

        error = string.Empty;
        return true;
    }

    private void ReloadConfigAndReply(CCSPlayerController? player, CommandInfo info)
    {
        if (!TryReloadConfig(out string error, out int warnings))
        {
            info.ReplyToCommand(Config.Settings.Tag + Localizer.ForPlayer(player, "Config reload failed, the previous config is kept") + ": " + error);
            return;
        }

        ReloadTags();

        string reply = warnings == 0
            ? Localizer.ForPlayer(player, "Config reloaded, tags refreshed.")
            : Localizer.ForPlayer(player, "Config reloaded with {0} warnings, see the server log. Tags refreshed.", warnings);
        info.ReplyToCommand(Config.Settings.Tag + reply);
    }

    private void OnMapStart(string mapName)
    {
        WarmUpChatPrint();
        ReloadTags();
    }

    // Players dropped by the map change that did not return for one whole map are gone for good
    // (they left during the loading screen), so their state is purged here.
    private void OnMapEnd()
    {
        // Never purge someone who is connected right now (connect_full can arrive before Steam validates them)
        HashSet<ulong> connected = [];
        try
        {
            if (!string.IsNullOrEmpty(Server.MapName))
            {
                foreach (CCSPlayerController p in Utilities.GetPlayers())
                {
                    if (!p.IsBot && p.SteamID != 0)
                        connected.Add(p.SteamID);
                    if (p.AuthorizedSteamID is SteamID authorized)
                        connected.Add(authorized.SteamId64);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Listing connected players at map end failed");
        }

        foreach (ulong steamId in _returningLastMap)
        {
            if (!connected.Contains(steamId))
                ForgetPlayer(steamId);
        }

        _returningLastMap.Clear();
        _returningLastMap.UnionWith(_returning);
        _returning.Clear();
    }

    private static void ForgetPlayer(ulong steamId)
    {
        PlayerTagsList.TryRemove(steamId, out _);
        PlayerTagOverrides.TryRemove(steamId, out _);
    }

    // The first use of CounterStrikeSharp's VirtualFunctions runs its static constructor, which
    // resolves every gamedata signature in it (about 0.5 s). Inside a say command that time is
    // charged to the client's netchan, and the engine drops the player with
    // NETWORK_DISCONNECT_OVERFLOW. Pay it here, outside any client message.
    private void WarmUpChatPrint()
    {
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(VirtualFunctions).TypeHandle);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not prepare the chat print functions");
        }
    }

    private void OnClientAuthorized(int playerSlot, SteamID steamId)
    {
        // No-op while the slot has no fully connected controller, player_connect_full resolves the tag then
        // The player is back, whatever the order of connect_full and validation
        _returning.Remove(steamId.SteamId64);
        _returningLastMap.Remove(steamId.SteamId64);

        if (string.IsNullOrEmpty(Server.MapName))
            return;

        CCSPlayerController? player = Utilities.GetPlayerFromSlot(playerSlot);
        if (player != null)
            ReloadTags(player);
    }

    public HookResult Command_Admins_Reloads(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/generic"))
            return HookResult.Continue;

        if (TryBeginReload(ref _lastReloadTick))
            ReloadConfigAndReply(player, info);

        return HookResult.Continue;
    }

    public HookResult Command_Groups_Reload(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/generic"))
            return HookResult.Continue;

        // Tags only, a groups reload does not change the tags config
        if (TryBeginReload(ref _lastGroupsReloadTick))
            ReloadTags();

        return HookResult.Continue;
    }

    [RequiresPermissions("@css/root")]
    public void Command_Tags_Reload(CCSPlayerController? player, CommandInfo info)
    {
        if (!TryBeginReload(ref _lastReloadTick))
        {
            info.ReplyToCommand(Config.Settings.Tag + Localizer.ForPlayer(player, "Tags were reloaded a moment ago, try again shortly."));
            return;
        }

        ReloadConfigAndReply(player, info);
    }

    private static bool TryBeginReload(ref long lastTick)
    {
        long now = Environment.TickCount64;
        if (now - lastTick < ReloadCooldownMs)
            return false;

        lastTick = now;
        return true;
    }

    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void Command_Visibility(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.HasTagIdentity())
        {
            return;
        }

        if (!player.HasVisibilityPermission())
        {
            info.ReplyToCommand(Config.Settings.Tag + Localizer.ForPlayer(player, "Missing required permission to use this command."));
            return;
        }

        if (player.GetVisibility())
        {
            player.SetVisibility(false);
            info.ReplyToCommand(Config.Settings.Tag + Localizer.ForPlayer(player, "Tags are now hidden"));
        }
        else
        {
            player.SetVisibility(true);
            info.ReplyToCommand(Config.Settings.Tag + Localizer.ForPlayer(player, "Tags are now visible"));
        }
    }

    [GameEventHandler]
    public HookResult OnPlayerConnect(EventPlayerConnectFull @event, GameEventInfo info)
    {
        if (@event.Userid is not CCSPlayerController player)
            return HookResult.Continue;

        // Fires again after a map change. A player who was dropped by the map change is back, and
        // RefreshPlayerTag keeps the state it holds for them (visibility, chat sound, API attributes).
        // Cleared before the identity check: connect_full can arrive before Steam validates the player.
        if (player.IsValid && !player.IsBot && player.SteamID != 0)
        {
            _returning.Remove(player.SteamID);
            _returningLastMap.Remove(player.SteamID);
        }

        if (!player.HasTagIdentity())
            return HookResult.Continue;

        RefreshPlayerTag(player);
        return HookResult.Continue;
    }

    [GameEventHandler(HookMode.Pre)]
    public HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        ulong steamId = 0;
        CCSPlayerController? player = @event.Userid;
        if (player != null && player.IsValid)
        {
            if (player.IsBot)
                return HookResult.Continue;

            // Only a validated SteamID counts, so an unvalidated client claiming someone else's
            // SteamID cannot clear the real owner's state
            if (player.AuthorizedSteamID?.SteamId64 == player.SteamID)
                steamId = player.SteamID;
        }

        // Otherwise use the SteamID64 the engine puts in the event (also when the controller is gone)
        if (steamId == 0 && @event.Xuid != 0)
            steamId = @event.Xuid;

        if (steamId == 0)
            return HookResult.Continue;

        // A map change drops every human with a SHUTDOWN reason and they reconnect to the next
        // map, so keep their state and wait for player_connect_full (or OnMapEnd to purge it).
        if (IsTransientDisconnectReason(@event.Reason))
        {
            _returning.Add(steamId);
            return HookResult.Continue;
        }

        _returning.Remove(steamId);
        _returningLastMap.Remove(steamId);
        ForgetPlayer(steamId);
        return HookResult.Continue;
    }

    [GameEventHandler(HookMode.Pre)]
    public HookResult OnPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        if (@event.Userid is not CCSPlayerController player || !player.HasTagIdentity())
            return HookResult.Continue;

        var tag = GetOrCreatePlayerTag(player, false);
        player.SetScoreTag(player.GetVisibility() ? tag.ScoreTag : string.Empty, force: true);
        return HookResult.Continue;
    }

    public HookResult OnSayCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.HasTagIdentity())
            return HookResult.Continue;

        string firstArg = info.GetArg(1);
        string text = GetSayText(info);
        // say "" text has an empty first argument but a real message, it must not skip the tag
        if (string.IsNullOrEmpty(firstArg) && string.IsNullOrEmpty(text))
            return HookResult.Continue;

        return ProcessChatCommand(player, firstArg, text, false);
    }

    public HookResult OnSayTeamCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.HasTagIdentity())
            return HookResult.Continue;

        string firstArg = info.GetArg(1);
        string text = GetSayText(info);
        if (string.IsNullOrEmpty(firstArg) && string.IsNullOrEmpty(text))
            return HookResult.Continue;

        return ProcessChatCommand(player, firstArg, text, true);
    }

    private static bool IsCssChatCommand(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        return StartsWithAny(text, CoreConfig.PublicChatTrigger) || StartsWithAny(text, CoreConfig.SilentChatTrigger);
    }

    // Chat box text is as one quoted argument, and console or bind text unquoted, so read all of ArgString
    private static string GetSayText(CommandInfo info)
    {
        string text = info.ArgString;
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
    }

    private static bool StartsWithAny(string text, IEnumerable<string> prefixes)
    {
        foreach (string prefix in prefixes)
        {
            if (prefix.Length > 0 && text.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private HookResult ProcessChatCommand(CCSPlayerController player, string firstArg, string message, bool teamMessage)
    {
        if (!player.IsValid)
            return HookResult.Continue;

        if (IsCssChatCommand(firstArg))
            return HookResult.Continue;

        string cleanMessage = message.RemoveCurlyBraceContent();

        // Nothing left to say once color tokens and control characters are gone: swallow the
        // stock line without broadcasting or raising API events
        if (string.IsNullOrWhiteSpace(cleanMessage))
            return HookResult.Handled;

        string playerName = player.PlayerName.SanitizeName();
        if (playerName.Length == 0)
            playerName = "Player";

        var tag = GetOrCreatePlayerTag(player, false);

        MessageProcess messageProcess = new()
        {
            Player = player,
            Tag = !player.GetVisibility() ? Config.Default.Clone() : tag.Clone(),
            Message = cleanMessage,
            PlayerName = playerName,
            ChatSound = tag.ChatSound,
            TeamMessage = teamMessage
        };

        HookResult hookResult = Api.MessageProcessPre(messageProcess);

        if (hookResult >= HookResult.Handled)
            return hookResult;

        string deadname = player.PawnIsAlive || player.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist) ? string.Empty : Config.Settings.DeadName;
        string teamname = messageProcess.TeamMessage ? player.Team.Name() : string.Empty;

        Tag playerData = messageProcess.Tag;

        CsTeam team = player.Team;
        messageProcess.PlayerName = FormatMessage(team, deadname, teamname, playerData.ChatTag ?? string.Empty, playerData.NameColor ?? string.Empty, messageProcess.PlayerName);
        messageProcess.Message = FormatMessage(team, playerData.ChatColor ?? string.Empty, messageProcess.Message);

        hookResult = Api.MessageProcess(messageProcess);

        if (hookResult >= HookResult.Handled)
            return hookResult;

        // Send the formatted message
        string formattedMessage = $"{messageProcess.PlayerName}{ChatColors.White}{(messageProcess.Message?.StartsWith(' ') == true ? ":" : ": ")}{messageProcess.Message}";

        // CS2 ignores a color code at the very start of a chat line, which leaves the whole line white
        if (char.IsControl(formattedMessage[0]))
            formattedMessage = " " + formattedMessage;

        SendChat(player, formattedMessage, messageProcess.TeamMessage);

        Api.MessageProcessPost(messageProcess);

        return HookResult.Handled; // Block the original message
    }

    private ConVar<bool>? _deadTalkConVar;
    private bool _chatCvarsBroken;

    // True when sv_deadtalk is false, as in the stock chat. sv_allchat does not lift this (stock CS2
    // hides dead chat from the living with sv_allchat 1 and sv_deadtalk 0), and sv_full_alltalk is
    // voice only. Read on every message so a change takes effect at once. A cvar that is missing or
    // cannot be read counts as "do not filter".
    private bool ShouldHideDeadFromLiving()
    {
        if (_chatCvarsBroken)
            return false;

        try
        {
            _deadTalkConVar ??= ConVar<bool>.Find("sv_deadtalk");
            if (_deadTalkConVar == null)
                return false;

            return !_deadTalkConVar.Value;
        }
        catch (Exception ex)
        {
            // Logged once, after that chat is simply not filtered by alive state
            _chatCvarsBroken = true;
            Logger.LogWarning(ex, "Could not read the chat cvars, chat is not filtered by alive state");
            return false;
        }
    }

    // A message from a player without a living pawn (dead or spectator) only reaches players who are
    // not alive, and only when sv_deadtalk is false (see
    // ShouldHideDeadFromLiving). say_team also needs the same team. The sender always gets the line.
    // The engine's own SourceTV and bot clients are skipped, a failure on one player never stops the rest.
    private void SendChat(CCSPlayerController sender, string line, bool teamMessage)
    {
        try
        {
            bool hideFromLiving = !sender.PawnIsAlive && ShouldHideDeadFromLiving();
            bool spectatorsOnly = sender.Team == CsTeam.Spectator && Config.Settings.SpectatorChatOnlyToSpectators;

            foreach (CCSPlayerController p in Utilities.GetPlayers())
            {
                try
                {
                    if (p.Index != sender.Index)
                    {
                        if (teamMessage && p.Team != sender.Team)
                            continue;

                        if (spectatorsOnly && p.Team != CsTeam.Spectator)
                            continue;

                        if (hideFromLiving && p.PawnIsAlive)
                            continue;
                    }

                    SendChatLine(p, line);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "Chat line skipped for one player");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Sending a chat line failed");
        }
    }

    // Bots (including the SourceTV controller, which has no chat client) are never sent chat
    private void SendChatLine(CCSPlayerController p, string line)
    {
        try
        {
            if (p.IsValid && !p.IsBot && p.Slot is >= 0 and < 64)
                p.PrintToChat(line);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "PrintToChat failed for slot {Slot}", p.Slot);
        }
    }
}
