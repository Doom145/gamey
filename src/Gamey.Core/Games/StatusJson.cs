using System.Text.Json.Nodes;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;

namespace Gamey.Core.Games;

/// <summary>
/// The `--json` output of `gamey games`, `bottle list`, `programs` and `debug list`, for the VS Code side bar and other
/// tools. Field names are snake_case; a field is added, never renamed, so older readers keep working.
/// </summary>
public static class StatusJson
{
    public static JsonArray Games(IEnumerable<GameDefinition> games, IReadOnlyList<Bottle> bottles, string recipesRoot, string? home = null)
    {
        var playtest = RecipeVersions.Status(recipesRoot).ToDictionary(s => s.Setup);
        return Arr(games.Select(g =>
        {
            var mine = Library.BottlesOf(g, bottles);
            var states = Library.InstallStates(g, bottles, recipesRoot, home);
            var o = new JsonObject
            {
                ["id"] = g.Id,
                ["title"] = g.Title,
                ["description"] = g.Description,
                ["state"] = Library.StateOf(g, bottles, states),
                ["installed"] = mine.Count > 0,
                ["free"] = g.Free,
                ["file"] = g.FilePath,
                ["installs"] = Arr(states.Select(s =>
                {
                    var i = new JsonObject { ["name"] = s.Install.Name, ["recipe"] = s.Install.Recipe, ["description"] = s.Install.Description, ["bottle"] = s.Bottle?.Slug };
                    if (s.Install.Recipe is { } setup && playtest.TryGetValue(setup, out var pt)) i["playtest"] = Playtest(pt);
                    if (g.WipWarning(recipesRoot, s.Install.Name) is { } unfinished) i["wip"] = unfinished;
                    i["platform"] = s.IsMacOS ? Platforms.MacOS : Platforms.Windows;
                    if (s.Store is { } store) i["store"] = new JsonObject { ["name"] = store.Name, ["app_id"] = store.AppId };
                    if (s.IsMacOS)
                    {
                        i["app"] = s.MacAppId;
                        i["app_installed"] = s.MacApp is not null;
                    }
                    if (s.UsesSharedSteam)
                    {
                        i["shared_steam"] = true;
                        i["steam_app"] = s.SteamAppId;
                        i["in_shared_steam"] = s.InSharedSteam;
                        if (s.SteamApp is { } app) i["steam_name"] = app.Name;
                    }
                    return i;
                })),
                ["bottles"] = Arr(mine.Select(b => JsonValue.Create(b.Slug))),
            };
            if (g.WipWarning(recipesRoot) is { } wip) o["wip"] = wip;
            if (g.Icon is not null) o["icon"] = g.Icon;
            return o;
        }));
    }

    /// <summary>`gamey recipe status --json`: every setup's play-test state (see <see cref="Playtest"/>).</summary>
    public static JsonArray RecipeStatus(IEnumerable<SetupStatus> all) => Arr(all.Select(s =>
    {
        var o = Playtest(s);
        o["setup"] = s.Setup;
        o["game"] = s.Game;
        return (JsonNode)o;
    }));

    /// <summary>Where a setup stands against its lock: state (tested, changed_since_tested, bumped_untested, not_locked, broken), when, the note, what changed.</summary>
    public static JsonObject Playtest(SetupStatus s)
    {
        var o = new JsonObject
        {
            ["state"] = s.State switch
            {
                PlaytestState.Tested => "tested",
                PlaytestState.ChangedSinceTested => "changed_since_tested",
                PlaytestState.BumpedUntested => "bumped_untested",
                PlaytestState.NotLocked => "not_locked",
                _ => "broken",
            },
            ["changes"] = new JsonArray(s.Changes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["problems"] = new JsonArray(s.Problems.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
        };
        if (s.Tested is not null && s.Tested != RecipeVersions.BumpedTested) o["tested"] = s.Tested;
        if (s.Note is not null) o["note"] = s.Note;
        if (s.Wip is not null) o["wip"] = true;
        return o;
    }

    /// <param name="withApp">The bottles of Mac games whose app is installed; null: not looked up.</param>
    public static JsonArray Bottles(IEnumerable<Bottle> bottles, IReadOnlySet<string> running, string home, IReadOnlySet<string>? withApp = null) =>
        Arr(bottles.Select(b =>
        {
            var s = b.Config.Settings;
            var o = new JsonObject
            {
                ["slug"] = b.Slug,
                ["name"] = b.Config.Name,
                ["recipe"] = b.Config.Recipe,
                ["game"] = b.Config.Game,
                ["status"] = b.Status,
                ["running"] = running.Contains(b.Slug),
                ["folder"] = b.Layout.Root,
                ["created"] = b.Config.Created,
                ["platform"] = s.IsMacOS ? Platforms.MacOS : Platforms.Windows,
                ["game_program"] = s.GameProgram,
                ["features"] = Arr(s.Features.Select(Feature)),
                ["extra_features"] = Arr(b.Config.ExtraFeatures.Select(Feature)),
                ["debug_tags"] = Arr(b.Config.DebugTags.Select(t => JsonValue.Create(t))),
            };
            if (s.Store is not null) o["store"] = new JsonObject { ["name"] = s.Store, ["app_id"] = s.StoreAppId };
            if (s.IsMacOS && withApp is not null) o["app_installed"] = withApp.Contains(b.Slug);
            if (s.Engine is not null)
            {
                o["engine"] = s.Engine;
                o["engine_built"] = s.EngineFingerprint is { } fp && new EngineStore(home).IsBuilt(s.Engine, fp);
            }
            return o;
        }));

    /// <summary>
    /// The shared Steam: whether Steam is installed there, and every app it has (with the setups that start it).
    /// `mac` is the person's own Steam for Mac, which has nothing to do with it.
    /// </summary>
    public static JsonObject SharedSteamInfo(string home, string recipesRoot, IEnumerable<GameDefinition> games, IReadOnlyList<Bottle> bottles, Native.MacSteamState? mac = null)
    {
        var states = games.SelectMany(g => Library.InstallStates(g, bottles, recipesRoot, home).Select(s => (Game: g.Title, State: s))).ToList();
        var users = states.Where(x => x.State.SteamAppId is not null).Select(x => (x.State.SteamAppId!, x.Game, x.State.Install.Recipe)).ToList();
        var macUsers = states.Where(x => x.State is { IsMacOS: true, Store: { Name: Stores.Steam, AppId: not null } }).Select(x => (x.State.Store!.AppId!, x.Game, x.State.Install.Recipe)).ToList();
        var info = new JsonObject
        {
            ["folder"] = SharedSteam.Dir(home),
            ["installed"] = !SharedSteam.NeedsInstall(home),
            ["running_in"] = SharedSteam.Holder(home)?.Bottle,
            ["opens_in"] = SharedSteam.BottleToOpen(home, bottles)?.Slug,
            ["management"] = new JsonObject { ["bottle"] = SharedSteam.ManagementBottle, ["exists"] = bottles.Any(b => SharedSteam.IsManagement(b.Slug)) },
            ["apps"] = Apps(SteamApps.Installed(home), users),
        };
        if (mac is not null) info["mac"] = new JsonObject { ["installed"] = mac.Installed, ["signed_in"] = mac.SignedIn, ["open"] = mac.Open, ["apps"] = Apps(mac.Games, macUsers) };
        return info;
    }

    private static JsonArray Apps(IEnumerable<SteamApp> apps, IReadOnlyList<(string AppId, string Game, string? Recipe)> users) => Arr(apps.Select(a => new JsonObject
    {
        ["appid"] = a.AppId, ["name"] = a.Name, ["installed"] = a.Installed, ["size"] = a.SizeOnDisk,
        ["games"] = Arr(users.Where(u => u.AppId == a.AppId).Select(u => u.Game).Distinct().Select(g => JsonValue.Create(g))),
        ["setups"] = Arr(users.Where(u => u.AppId == a.AppId).Select(u => JsonValue.Create(u.Recipe))),
    }));

    public static JsonArray Programs(IEnumerable<ProgramEntry> programs) =>
        Arr(programs.Select((p, i) => new JsonObject
        {
            ["number"] = i + 1,
            ["name"] = p.Name,
            ["path"] = p.Path,
            ["arguments"] = p.Arguments,
            ["source"] = p.Source,
            ["pinned"] = p.Pinned,
        }));

    public static JsonArray DebugTags(IEnumerable<DebugTagInfo> catalog, Bottle? bottle)
    {
        var on = bottle?.Config.DebugTags.ToHashSet() ?? [];
        var used = bottle?.Config.Settings.Features.Select(f => f.Name).ToHashSet() ?? [];
        return Arr(catalog.Select(t => new JsonObject
        {
            ["feature"] = t.Feature,
            ["tag"] = t.Tag,
            ["name"] = t.FullName,
            ["kind"] = t.Kind,
            ["description"] = t.Description,
            ["on"] = on.Contains(t.FullName) || on.Contains(t.Tag),
            ["feature_used"] = bottle is null || used.Contains(t.Feature),
        }));
    }

    private static JsonObject Feature(FeatureUse f) => new() { ["name"] = f.Name, ["options"] = Arr(f.Options.Select(o => JsonValue.Create(o))) };

    private static JsonArray Arr(IEnumerable<JsonNode?> items) => new(items.ToArray());

    public static string Write(JsonNode node) => node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}
