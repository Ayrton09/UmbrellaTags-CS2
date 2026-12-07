<div align="center">

# Umbrella Tags

**Scoreboard and chat tags for Counter-Strike 2, built on CounterStrikeSharp.**

[![Release](https://img.shields.io/github/v/release/Ayrton09/UmbrellaTags-CS2?style=flat-square&color=success)](https://github.com/Ayrton09/UmbrellaTags-CS2/releases)
[![License](https://img.shields.io/github/license/Ayrton09/UmbrellaTags-CS2?style=flat-square)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/)
[![CounterStrikeSharp](https://img.shields.io/badge/CounterStrikeSharp-1.0.381-F5834A?style=flat-square)](https://docs.cssharp.dev/)

</div>

---

A tag plugin for CounterStrikeSharp that gives players a scoreboard tag, a chat tag, a name color and a chat color. Tags are assigned from a TOML config by SteamID64, admin group or permission flag, and other plugins can change them at runtime through the shared `TagsApi` assembly.

Umbrella Tags replaces the stock chat line with its own formatted line: `[dead marker][team label]<ChatTag><NameColor>Name: <ChatColor>Message`. The team label is only added to team chat (`say_team`), and the dead marker only for dead T and CT players. Messages that start with a CounterStrikeSharp chat trigger (`!` and `/` by default, from `core.json`) are left to CounterStrikeSharp. Players can hide their own tags with a toggle command.

> Based on [cs2-tags](https://github.com/schwarper/cs2-tags) by schwarper and the [M-archand fork](https://github.com/M-archand/cs2-tags). Fully compatible with plugins written for the cs2-tags API.

## Contents

- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Migrating from cs2-tags](#migrating-from-cs2-tags)
- [Commands](#commands)
- [Configuration](#configuration)
- [Colors](#colors)
- [For developers (API)](#for-developers-api)
- [Chat order and recipients](#chat-order-and-recipients)
- [Known limitations](#known-limitations)
- [Building from source](#building-from-source)
- [Credits](#credits)
- [License](#license)
- [Changelog](#changelog)

## Features

- Scoreboard tag (clan tag), chat tag, name color and chat color per player
- Tags by SteamID64, admin group (`#group`) or permission flag (`@permission`), with a `[Default]` tag for everyone else
- Team labels and a dead marker in chat, color tokens in any letter case
- A visibility toggle so players can hide their own tags
- Config checked at every load and reload, with one log warning per problem
- Reload commands that keep the previous config when the new file is invalid
- Public chat is sent per player, so the first public chat message after a server start no longer disconnects the sender with a netchan overflow
- Dead and spectator chat hidden from living players with `sv_deadtalk 0`, like the stock chat
- Tag state survives map changes, and a hot reload publishes a fresh API instance
- Refuses to load next to the original cs2-tags instead of answering every chat line twice
- Copies an existing cs2-tags config on first load
- `TagsApi` for other plugins, binary compatible with the cs2-tags API

## Requirements

- CounterStrikeSharp **v1.0.369** or newer, the first .NET 10 build. The plugin is built against **v1.0.381**.
- .NET 10 runtime (the plugin targets `net10.0`).
- `#group` and `@permission` roles use the CounterStrikeSharp admin system (`admins.json` / `admin_groups.json`).
- Steam validation: players are tagged once Steam has validated them. On servers started with `-insecure` or with `sv_lan 1`, no player is tagged, just as CounterStrikeSharp admin permissions do not apply there. Bots and players that are not validated have no tag and their chat stays stock.

## Installation

1. Extract the release zip into `game/csgo/`. It adds `addons/counterstrikesharp/plugins/umbrellatags/` and `addons/counterstrikesharp/shared/TagsApi/`.
2. Start the server once. Umbrella Tags copies `plugins/umbrellatags/umbrellatags.example.toml` to `configs/plugins/umbrellatags/umbrellatags.toml`; edit that file.
3. Run `css_tags_reload` (needs `@css/root`) after editing. It replies with a success line and the number of config warnings, or with the parse error, and a failed reload keeps the previous config. `css_admins_reload` also re-reads the config and refreshes tags after admin changes, and replies the same way.

Keys in `umbrellatags.toml` are case-sensitive. An unknown key (for example `role` instead of `Role`) stops Umbrella Tags from loading at server start, and the server log names the line. Fix the file and restart the server.

## Migrating from cs2-tags

1. Stop the server.
2. Delete `addons/counterstrikesharp/plugins/cs2-tags/`. Umbrella Tags does not load while that folder is installed, and logs an error that says so.
3. Extract the Umbrella Tags zip into `game/csgo/`. It replaces `addons/counterstrikesharp/shared/TagsApi/` with the current `TagsApi.dll`.
4. Start the server. A full restart is needed, not a hot reload, because the old shared `TagsApi.dll` stays in memory until then.

Your config is copied for you: if `configs/plugins/umbrellatags/umbrellatags.toml` does not exist and `configs/plugins/cs2-tags/cs2-tags.toml` does, Umbrella Tags copies the old file to the new path and logs it. From then on only the new file is read and edited, and the old one can be deleted. It is never moved or deleted by the plugin. If both files exist, the new one is used and one warning is logged.

Commands (`css_tags_reload`, `css_toggletags`, `css_visibility`), config keys and the plugin API are unchanged. Plugins that use the cs2-tags API keep working without a recompile.

A `cs2-tags.json` is not migrated, and Umbrella Tags logs a warning when it finds one without a TOML file. Copy its values by hand into `umbrellatags.toml`, using the example file as the format.

## Commands
- `css_tags_reload` - re-reads `umbrellatags.toml`, refreshes every player's tag and replies with a success line and the number of config warnings, or with the parse error (a failed reload keeps the previous config). Needs `@css/root` or the server console.
- `css_toggletags` / `css_visibility` (`!toggletags` in chat) - hides or shows the caller's own tags. Players only. Needs one of the `VisibilityPermissions` entries.
- `css_admins_reload` (CounterStrikeSharp) - Umbrella Tags also re-reads `umbrellatags.toml`, refreshes tags and replies the same way, when run from the console or by a player with `@css/generic`.
- `css_groups_reload` (CounterStrikeSharp) - Umbrella Tags refreshes tags without re-reading its config, with the same permission check.

Command-triggered reloads run at most once every 2 seconds. The names of the Umbrella Tags commands are set in the `[Commands]` section; changes to them take effect after `css_plugins reload "Umbrella Tags"` (the plugin name, in quotes) or a restart.

## Configuration

`addons/counterstrikesharp/configs/plugins/umbrellatags/umbrellatags.toml`:
```toml
[Settings]
# Prefix for replies from Umbrella Tags commands
Tag = "{Red}[CSS] "
# Shown before the name of dead T and CT players
DeadName = "☠ "
# Team labels, shown before the name in team chat
NoneName = "{White}(NONE) "
SpecName = "{Purple}(SPEC) "
TName = "{Yellow}(T) "
CTName = "{Blue}(CT) "
# Who may use the visibility toggle. '#' prefix = admin group, otherwise a permission flag. Empty list = everyone.
VisibilityPermissions = [ "@css/admin" ]
# true = spectator messages only reach other spectators. false = like the stock chat (dead players see them too).
SpectatorChatOnlyToSpectators = false

[Commands]
TagsReload = [ "css_tags_reload" ]
Visibility = [ "css_toggletags", "css_visibility" ]

# Used for players who match no [[Tags]] entry and for players who hid their tags
[Default]
ScoreTag = ""
ChatTag = "{Grey}[Player] "
ChatColor = "{White}"
NameColor = "{TeamColor}"

# Matched by SteamID64
[[Tags]]
Role = "76561198000000000"
ScoreTag = "[DEV]"
ChatTag = "{Red}[DEV] "
ChatColor = "{Green}"
NameColor = "{TeamColor}"

# Matched by admin group
[[Tags]]
Role = "#OWNER"
ScoreTag = "[OWNER]"
ChatTag = "{Red}[OWNER] "
ChatColor = "{Green}"
NameColor = "{TeamColor}"

# Matched by permission flag
[[Tags]]
Role = "@css/vip"
ScoreTag = "[VIP]"
ChatTag = "{Gold}[VIP] "
ChatColor = "{White}"
NameColor = "{Gold}"
```
Each player gets one tag, picked in this order:
1. The `[[Tags]]` entry whose `Role` is the player's SteamID64.
2. The first `#group` entry, in file order, for a group the player is in.
3. The first `@permission` entry, in file order, for a permission the player has.
4. `[Default]`.

A SteamID64 entry always wins over group entries, and a group entry always wins over permission entries, wherever they are in the file. Each `[[Tags]]` entry stands alone: a key left out is empty, it is not taken from `[Default]`. Entries of `VisibilityPermissions` are trimmed and must start with `@` or `#`; others are skipped with a warning, and if none is left the visibility command is open to every player, as with an empty list.

`ScoreTag` is the clan tag on the scoreboard and is plain text; color tokens do not work there. `ChatTag`, `ChatColor`, `NameColor` and the `[Settings]` strings take the color tokens listed below, in any letter case. Put a trailing space at the end of `ChatTag` to separate it from the name.

Tags are first applied once Steam has validated the player (CounterStrikeSharp `OnClientAuthorized`) and are resolved again when a player connects, on every map start and on every reload command. On servers without Steam validation (`-insecure`, `sv_lan 1`) no player is tagged, just as CounterStrikeSharp admin permissions do not apply there. Keys left out of `[Settings]` and `[Commands]` fall back to the values above, except `VisibilityPermissions`, which falls back to `[ "@css/admin", "@css/root" ]`.


## Colors
**Please do not use Default, use White instead**.
```
White
TeamColor
DarkRed
Green
LightYellow
LightBlue
Olive
Lime
Red
LightPurple
Purple
Grey
Yellow
Gold
Silver
Blue
DarkBlue
BlueGrey
Magenta
LightRed
Orange
```
`{TeamColor}` is the color of the player's team.

## For developers (API)

The plugin API is the same as the one in cs2-tags: the capability is still `tags:api`, the assembly is `TagsApi.dll` and the namespace is `TagsApi`. Reference `TagsApi.dll` (shipped in `shared/TagsApi/`) from your plugin project and do not copy it into your plugin folder; CounterStrikeSharp loads the shared copy. The assembly version stays at 1.2.1.0 so plugins compiled against cs2-tags 1.2.0 or 1.2.1 bind to it unchanged; it only rises if the public API grows.

### Example
```c#
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;
using TagsApi;
using static TagsApi.Tags;

namespace TagsExample;

public class TagsExample : BasePlugin
{
    public override string ModuleName => "Tags Example";
    public override string ModuleVersion => "1.0.0";

    private ITagApi? TagApi;

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        try
        {
            TagApi = ITagApi.Capability.Get();
        }
        catch (KeyNotFoundException)
        {
            // Umbrella Tags never loaded since the server started
            TagApi = null;
        }

        if (TagApi == null)
        {
            Logger.LogWarning("[Tags-Example] Umbrella Tags is not loaded");
            return;
        }

        TagApi.OnMessageProcessPre += OnMessageProcessPre;
        TagApi.OnMessageProcessPost += OnMessageProcessPost;
        TagApi.OnTagsUpdatedPost += OnTagsUpdatedPost;
    }

    public override void Unload(bool hotReload)
    {
        if (TagApi == null) return;

        TagApi.OnMessageProcessPre -= OnMessageProcessPre;
        TagApi.OnMessageProcessPost -= OnMessageProcessPost;
        TagApi.OnTagsUpdatedPost -= OnTagsUpdatedPost;
    }

    // Runs before the chat line is formatted. message.Tag is a copy, so changes apply to this line only.
    private HookResult OnMessageProcessPre(MessageProcess message)
    {
        // Handled or Stop drops the line: neither the Umbrella Tags line nor the stock chat line is sent
        if (message.Message.Contains("discord.gg", StringComparison.OrdinalIgnoreCase))
            return HookResult.Handled;

        // Show team chat in light blue without changing the player's saved tag
        if (message.TeamMessage)
            message.Tag.ChatColor = "{LightBlue}";

        return HookResult.Continue;
    }

    // Runs after the line was sent. PlayerName and Message now hold the formatted text with color codes.
    private void OnMessageProcessPost(MessageProcess message)
    {
        Logger.LogInformation("[Tags-Example] {Player} sent a {Scope} message", message.Player.PlayerName, message.TeamMessage ? "team" : "public");
    }

    // Runs after every ITagApi change to a player's tag and after the visibility toggle
    private void OnTagsUpdatedPost(CCSPlayerController player, Tag tag)
    {
        Logger.LogInformation("[Tags-Example] {Player} chat tag: '{ChatTag}', visible: {Visible}", player.PlayerName, tag.ChatTag, tag.Visibility);
    }

    [ConsoleCommand("css_viptag", "Gives the caller a VIP tag")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    [RequiresPermissions("@css/vip")]
    public void OnVipTagCommand(CCSPlayerController? caller, CommandInfo _)
    {
        if (caller == null || !caller.IsValid || TagApi == null) return;

        // SetAttribute replaces the value. The score tag is plain text, chat values take color tokens.
        TagApi.SetAttribute(caller, TagType.ScoreTag, "[VIP]");
        TagApi.SetAttribute(caller, TagType.NameColor, "{Gold}");

        // AddAttribute puts text before (Pre) or after (Post) the current value, and adds it again on every call
        string chatTag = TagApi.GetAttribute(caller, TagType.ChatTag) ?? string.Empty;
        if (!chatTag.Contains("[VIP]"))
            TagApi.AddAttribute(caller, TagType.ChatTag, TagPrePost.Pre, "{Gold}[VIP] ");
    }

    [ConsoleCommand("css_viptag_reset", "Restores the caller's tag from umbrellatags.toml")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
    public void OnVipTagResetCommand(CCSPlayerController? caller, CommandInfo _)
    {
        if (caller == null || !caller.IsValid || TagApi == null) return;

        // TagType is a flags enum, so one call can reset several attributes
        TagApi.ResetAttribute(caller, TagType.ScoreTag | TagType.ChatTag | TagType.NameColor);
    }
}
```

If your plugin changes a player's admin groups or permissions, refresh that player's config tag so a `#group` or `@permission` entry applies at once:
```c#
AdminManager.AddPlayerPermissions(target, "@css/vip");
TagApi?.ReloadTags(target);
```

### API
Umbrella Tags exposes `ITagApi` through the CounterStrikeSharp plugin capability `tags:api` (`ITagApi.Capability`). The capability name, the `TagsApi` assembly and namespace and every type are the same as in cs2-tags, so plugins written for the cs2-tags API keep working without a recompile. `ITagApi.Capability.Get()` throws `KeyNotFoundException` if Umbrella Tags has never loaded since the server started, and returns `null` after it was loaded and then unloaded. Catch the exception and null-check the result.

The `ITagApi` interface exposes:
- `void SetAttribute(player, types, value)` - replaces every attribute in `types` with `value`. A score tag change is sent to the scoreboard at once, except for a player who has hidden tags: their score tag is stored and shown when they show tags again. `AddAttribute` and `ResetAttribute` treat the score tag the same way.
- `void AddAttribute(player, types, prePost, value)` - puts `value` before (`TagPrePost.Pre`) or after (`TagPrePost.Post`) the current value of every attribute in `types`. Each call adds it again.
- `string? GetAttribute(player, type)` - returns the current value of one attribute. Returns `null` for a combined flag value.
- `void ResetAttribute(player, types)` - restores the attributes in `types` to the player's config tag and stops keeping the API value.
- `bool GetPlayerVisibility(player)` / `void SetPlayerVisibility(player, value)` - same as the visibility command. A hidden player chats with the `[Default]` tag and has no score tag.
- `bool GetPlayerChatSound(player)` / `void SetPlayerChatSound(player, value)` - stores the value only, see [Known limitations](#known-limitations).
- `void ReloadTags()` - resolves the config tag again for every connected player. It does not re-read `umbrellatags.toml`.
- `void ReloadTags(player)` - same for one player, for example after your plugin changed their groups or permissions.
- Events: `OnMessageProcessPre`, `OnMessageProcess`, `OnMessageProcessPost`, `OnTagsUpdatedPre`, `OnTagsUpdatedPost`.

Values set with `SetAttribute` / `AddAttribute` and the visibility state stay through `css_tags_reload`, admin reloads, `ReloadTags` and map changes. They are cleared by `ResetAttribute` or when the player disconnects. A map change is not a disconnect: players dropped by it are expected back, and their state is purged only if they have not returned after one whole map.

Events:
- `HookResult OnMessageProcessPre(MessageProcess)` - before the line is formatted. `Tag` is a copy of the player's tag, `PlayerName` and `Message` have braces (`Message`: whole `{...}` tokens), control characters and U+2028 / U+2029 removed. Change `Tag`, `PlayerName`, `Message` or `TeamMessage` to change this line. Return `Handled` or `Stop` to drop the line.
- `HookResult OnMessageProcess(MessageProcess)` - after formatting, before the line is sent. `PlayerName` and `Message` hold the final text with color codes. Return `Handled` or `Stop` to drop the line.
- `void OnMessageProcessPost(MessageProcess)` - after the line was sent.
- `void OnTagsUpdatedPre(player, tag)` / `void OnTagsUpdatedPost(player, tag)` - before and after each `SetAttribute`, `AddAttribute`, `ResetAttribute`, `SetPlayerVisibility` and `SetPlayerChatSound` call, and the visibility command. They are not raised for config reloads or map changes. A change made from inside a handler of one of these two events does not raise that same event again (re-entrancy guard); it is applied normally.

With several subscribers on a message event, the highest `HookResult` wins. A subscriber that throws is logged with its type, method and event name, and the other subscribers still run.

Types (`using static TagsApi.Tags;`):
- `TagType` (flags) - `None`, `ScoreTag`, `ChatTag`, `NameColor`, `ChatColor`.
- `TagPrePost` - `Pre`, `Post`.
- `Tag` - `Role`, `ScoreTag`, `ChatTag`, `ChatColor`, `NameColor`, `Visibility`, `ChatSound`, `Clone()`.
- `MessageProcess` - `Player`, `Tag`, `PlayerName`, `Message`, `ChatSound`, `TeamMessage`.

Rules for API consumers:
- Call every `ITagApi` member and subscribe to events from the game thread only.
- Bots and players that Steam has not validated yet are skipped: setters do nothing, `GetAttribute` returns `null` and the `bool` getters return `false`. No message events are raised for them, and their chat stays stock.
- Resolve the API in `OnAllPluginsLoaded` or on each use, catch `KeyNotFoundException` and null-check the result.
- Do not keep the `ITagApi` instance across a Umbrella Tags reload. When Umbrella Tags is hot reloaded it unloads the old instance, drops every event subscription and publishes a fresh instance through `TagsApiHost` (a new object on every load, so a plugin that compares the instance by reference notices the change). Resolve the API again and subscribe again; reloading your plugin after Umbrella Tags is the simplest way.


## Chat order and recipients

Umbrella Tags listens to `say` and `say_team` and answers every public message itself. CounterStrikeSharp stops at the first listener for a command that returns `Handled` or higher, so a plugin whose `say` listener runs after Umbrella Tags would never see the message (an `rtv` or `rank` trigger, a menu number, a gag). Umbrella Tags therefore registers its chat listeners in `OnAllPluginsLoaded`, after every plugin has registered its own in `Load`. If another plugin that listens to `say` is loaded (`css_plugins load`) or hot reloaded after Umbrella Tags, it is registered after Umbrella Tags and stops seeing chat until the server restarts or Umbrella Tags is reloaded after it (`css_plugins reload "Umbrella Tags"`).

Recipients: with `sv_deadtalk 0`, a message from a player without a living pawn (dead or spectator) is sent only to players who are not alive, like the stock chat. `sv_allchat` does not change this, and `sv_full_alltalk` only affects voice. With `sv_deadtalk 1`, or if it cannot be read, nobody is filtered by alive state. The game mode configs set `sv_deadtalk` (competitive sets it to 1), so set your own value in a config that runs after them, for example `cfg/gamemode_competitive_server.cfg`. The cvar is read on every message. With `[Settings] SpectatorChatOnlyToSpectators = true`, messages from spectators (public and team chat) only reach other spectators, whatever the cvars say. `say_team` always stays inside the sender's team, and the sender always gets their own line. Bots and SourceTV (GOTV) get no chat line.

Not covered: `sv_talk_enemy_dead` and `sv_talk_enemy_living` are not read.

## Known limitations
`ChatSound` currently has no effect. The key is still accepted on `[Default]` and `[[Tags]]`, and `ITagApi.GetPlayerChatSound` / `SetPlayerChatSound` still exist, so existing configs and plugins keep working, but no chat sound is played or muted. It is kept for a future fix.

## Building from source

Needs the .NET 10 SDK.

```
dotnet build UmbrellaTags/UmbrellaTags.csproj -c Release
```

The output goes to `BuildOutput/`: `plugins/umbrellatags/` (plugin dll, deps file and example config) and `shared/TagsApi/` (the API dll). The build works on Windows and Linux.

## Credits

- [schwarper](https://github.com/schwarper/), author of the original cs2-tags plugin.
- [M-archand](https://github.com/M-archand/cs2-tags), whose fork (1.2.x) this plugin continues.
- [Hextags plugin for CSGO](https://github.com/Hexer10/HexTags)
- [Mesharsky](https://github.com/Mesharsky), author of a large part of the plugin API.
- [@daffyyyy](https://github.com/daffyyyy/)
- [@Yarukon](https://github.com/Yarukon)

## License

GPL-3.0, see [LICENSE](LICENSE). This is a modified version of cs2-tags; changes are listed in [CHANGELOG.md](CHANGELOG.md).

## Changelog

See [CHANGELOG.md](CHANGELOG.md).
