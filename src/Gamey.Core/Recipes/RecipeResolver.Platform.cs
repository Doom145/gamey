using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>`platform:` and `store:`: what a game runs on and where it comes from, and what a Mac app can't have.</summary>
public sealed partial class RecipeResolver
{
    private static void CollectPlatform(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "platform") is { } p)
        {
            var value = (p as YamlScalarNode)?.Value ?? "";
            if (!Platforms.All.Contains(value))
                Report(ctx, node, Severity.Error, $"'{value}' isn't a platform.", path, Line(p), $"Use one of: {string.Join(", ", Platforms.All)}.");
            else
            {
                ctx.Platform = new SourcedValue(value, path, Line(p));
                ctx.Res.Platform = value;
                if (value == Platforms.MacOS) NeedsMacOSProtocol(root, "platform: macos", path, Line(p), node, ctx);
            }
        }
        if (Child(root, "store") is not { } s) return;
        const string Example = "Write it as:\n    store:\n      name: steam\n      app_id: \"730\"";
        if (s is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "'store' needs a name (and the game's app_id there).", path, Line(s), Example); return; }
        CheckKeys(m, "store", path, node, ctx);
        var name = Scalar(m, "name");
        if (Stores.Find(name) is not { } store)
        {
            var names = Stores.All.Select(x => x.Name).ToList();
            Report(ctx, node, Severity.Error, name is null ? "'store' needs a name." : $"There is no store called '{name}'.", path, Line(s),
                (name is not null && KeyHints.Suggest(name, names) is { } near ? $"Did you mean '{near}'? " : "") + $"Stores: {string.Join(", ", names)}.");
            return;
        }
        var id = Scalar(m, "app_id");
        if (id is not null && store.IdPattern is null)
            Report(ctx, node, Severity.Warning, $"{store.Title} has no app_id Gamey uses.", path, LineOf(m, "app_id"), "Leave the line out.");
        else if (id is null ? store.NeedsId : store.IdPattern is not null && !store.IsId(id))
            Report(ctx, node, Severity.Error, id is null ? $"A game from {store.Title} needs its 'app_id'." : $"'{id}' isn't an id of {store.Title}.", path, id is null ? Line(s) : LineOf(m, "app_id"),
                "It is the number in the game's address in that store.");
        ctx.Store = (new StoreUse(store.Name, id), path, Line(s));
        ctx.Res.Store = ctx.Store.Value.Use;
    }

    /// <summary>A Gamey that doesn't know Mac apps skips the key with a warning and looks for Wine; the higher protocol makes it say "Update Gamey".</summary>
    private static void NeedsMacOSProtocol(YamlMappingNode root, string what, string path, int line, IncludeNode node, Ctx ctx)
    {
        if (int.TryParse(Scalar(root, "protocol"), out var n) && n >= KeyHints.MacOSProtocol) return;
        Report(ctx, node, Severity.Error, $"'{what}' needs recipe protocol {KeyHints.MacOSProtocol}.", path, line, $"Write  protocol: {KeyHints.MacOSProtocol}  after 'kind:', so an older Gamey asks for an update instead of starting Wine.");
    }

    private static void CheckPlatform(string rootPath, Ctx ctx)
    {
        var res = ctx.Res;
        void Error(string message, string file, int line, string? hint = null) => Report(ctx, res.Tree, Severity.Error, message, file, line, hint);

        if (ctx.Store is { } s && Stores.Find(s.Use.Name) is { } store)
        {
            var on = res.IsMacOS ? "a Mac app" : "a Windows game";
            if (!store.Platforms.Contains(res.Platform))
                Error($"{store.Title} has no games for platform: {res.Platform}.", s.File, s.Line, $"It is for: {string.Join(", ", store.Platforms)}.");
            else if (!store.Ready.Contains(res.Platform))
                Error($"This Gamey can't install {on} from {store.Title} yet.", s.File, s.Line, "It may come with an update of Gamey.");
            else if (store.Name == Stores.Steam && ctx.Merged.TryGetValue("launch.arguments", out var args)
                     && Bottles.SteamApps.AppIdOf(args.Values.Select(v => v.Text).ToList()) is { } started && started != s.Use.AppId)
                Report(ctx, res.Tree, Severity.Warning, $"The store says Steam game {s.Use.AppId}, but {started} is started.", s.File, s.Line, "Both should be the same number.");
        }

        foreach (var f in res.Features)
            if (res.FixInfo.TryGetValue("feature:" + f.Name, out var info) && !(info.Scope?.Fits(res.Platform) ?? !res.IsMacOS))
                Error(res.IsMacOS ? $"The feature '{f.Name}' is for Windows games in Wine; this game is a Mac app." : $"The feature '{f.Name}' is for Mac apps; this game runs in Wine.", info.File, 1,
                    res.IsMacOS ? "Leave it out. Features for Mac apps say  platform: macos  in their scope." : "Leave it out, or write  platform: macos  if the game is a Mac app.");

        ctx.Merged.TryGetValue("launch.app", out var app);
        if (!res.IsMacOS)
        {
            if (app is not null) Error("'launch.app' starts a Mac app, but this recipe is for a Windows game.", app.Last.File, app.Last.Line, "Use  program:  or add  platform: macos.");
            return;
        }
        if (app is null && ctx.Store?.Use is { Name: Stores.Steam, AppId: not null }) { }   // Steam's number finds it
        else if (app is null) Error("A Mac game needs the app it starts.", ctx.Platform?.File ?? rootPath, ctx.Platform?.Line ?? 1, "Write it as:\n    launch:\n      app: com.example.game");
        else if (!Native.NativeApps.IsBundleId(app.Last.Text)) Error($"'{app.Last.Text}' isn't a bundle id.", app.Last.File, app.Last.Line, "It looks like com.example.game  (mdls -name kMDItemCFBundleIdentifier /Applications/Game.app).");

        void No(string key, string file, int line) => Error($"'{key}' is for Windows games in Wine; this game is a Mac app.", file, line, "Remove it.");
        if (ctx.EngineChoice is { } e) No("engine", e.File, e.Line);
        if (ctx.GameProgram is { } g) No("game_program", g.File, g.Line);
        if (res.ShaderWarmup is not null) No("shader_warmup", rootPath, 1);
        if (res.Runtimes.Count > 0) No("runtime: " + res.Runtimes[0].Name, rootPath, 1);
        foreach (var entry in ctx.Merged.Values)
        {
            var key = entry.Path.Split('.', '[')[0];
            if (key is "wine" or "registry" or "dll_overrides" or "setup" or "files") No(key, entry.Last.File, entry.Last.Line);
            else if (entry.Path == "launch.program") No(entry.Path, entry.Last.File, entry.Last.Line);
            else if (entry.Path.StartsWith("environment.WINE_WRAP_PROGRAM_")) No("processes", entry.Last.File, entry.Last.Line);
            else if (entry.Path.StartsWith("environment.DYLD_")) Error($"'{entry.Path["environment.".Length..]}' isn't allowed for a Mac app: Gamey loads nothing into it.", entry.Last.File, entry.Last.Line, "Remove it.");
        }
    }
}
