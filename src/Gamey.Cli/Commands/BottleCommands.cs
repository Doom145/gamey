using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;

namespace Gamey.Cli.Commands;

/// <summary>Making, changing and deleting bottles.</summary>
internal static class BottleCommands
{
    public static async Task<int> Run(CliContext c)
    {
        var service = c.Service();
        switch (c.Args[1])
        {
            case "create":
            {
                var name = c.Pos(2, "bottle name");
                var recipe = c.Opt("--recipe");
                Console.WriteLine($"Creating '{name}' from recipe '{recipe}' in {service.Home}…");
                var created = await service.CreateAsync(name, recipe);
                Print(created);
                NextStep.Print(service, c.Recipes, created);
                RecipeCommands.PrintFitAndTested(c, created);
                return c.Has("--verify") ? await TestCommands.Verify(c, service, created.Slug) : 0;
            }
            case "list":
            {
                var all = service.List();
                if (c.Has("--json"))
                {
                    var running = await RunningBottles.FindAsync(all);
                    var withApp = new HashSet<string>();
                    foreach (var b in all) if (await service.MacAppAsync(b, c.Cancel) is not null) withApp.Add(b.Slug);
                    Console.WriteLine(StatusJson.Write(StatusJson.Bottles(all, running, service.Home, withApp)));
                    return 0;
                }
                if (all.Count == 0) Console.WriteLine("No bottles yet. Set a game up:  gamey install <game>   (see: gamey games)");
                var on = await RunningBottles.FindAsync(all);
                foreach (var b in all) Console.WriteLine($"{b.Slug,-24} {(on.Contains(b.Slug) ? "running" : b.Status),-12} recipe: {b.Config.Recipe}");
                return 0;
            }
            case "show":
            {
                var b = service.Get(c.Pos(2, "bottle name"));
                Print(b);
                NextStep.Print(service, c.Recipes, b);
                Console.WriteLine();
                Console.WriteLine(File.ReadAllText(b.Layout.ConfigFile));
                if (File.Exists(b.Layout.InitLog)) Console.WriteLine("--- logs/init.log ---\n" + File.ReadAllText(b.Layout.InitLog));
                return 0;
            }
            case "init": return PrintWithNext(c, service, await service.InitializeAsync(c.Pos(2, "bottle name")));
            case "verify": return await TestCommands.Verify(c, service, c.Pos(2, "bottle name"));
            case "setup":
            {
                var steps = await BottleSetup.RunAsync(service, c.Pos(2, "bottle name"), Console.WriteLine, (s, d, t) => Terminal.Download(d, t), ct: c.Cancel);
                Console.Error.WriteLine();
                foreach (var st in steps) Console.WriteLine($"✔ {st.Title}" + (st.ExitCode is { } code ? $"  (exit code {code}, log: {st.LogFile})" : ""));
                Console.WriteLine($"Installer finished. Start the program with:  gamey start {c.Pos(2, "bottle name")}");
                return steps.Any(x => x.ExitCode is > 0) ? 1 : 0;
            }
            case "recreate":
            {
                var name = c.Pos(2, "bottle name");
                service.Get(name);   // a wrong name is said before the question
                if (!Confirmed(c, $"Start '{name}' over? This deletes everything installed in it (mods and the shared Steam are kept).")) return 1;
                return PrintWithNext(c, service, await service.RecreateAsync(name));
            }
            case "refresh":
            {
                var refreshed = await service.RefreshAsync(c.Pos(2, "bottle name"), c.Cancel);
                PrintRefresh(refreshed);
                RecipeCommands.PrintFitAndTested(c, refreshed.Bottle);
                return 0;
            }
            case "debug" when c.Args.Length > 2 && c.Args[2] is "on" or "off":
            {
                // gamey bottle debug on <bottle> <tag>…   /   gamey bottle debug off <bottle> <tag>…
                var slug = c.Pos(3, "bottle name");
                var tags = c.Args.Skip(4).Where(a => !a.StartsWith("--")).SelectMany(a => CliContext.List(a)).ToList();
                if (tags.Count == 0) throw new BottleException("Name at least one debug tag (see: gamey debug list " + slug + ").");
                var r = c.Args[2] == "on" ? await service.SetDebugTagsAsync(slug, tags, [], c.Cancel) : await service.SetDebugTagsAsync(slug, [], tags, c.Cancel);
                PrintRefresh(r);
                Console.WriteLine(r.Bottle.Config.DebugTags.Count == 0 ? "  no debug tags on." : $"  debug tags on: {string.Join(", ", r.Bottle.Config.DebugTags)}");
                return 0;
            }
            case "feature" when c.Args.Length > 2 && c.Args[2] is "add" or "remove":
            {
                // gamey bottle feature add <bottle> <feature> [--option x]…   /   gamey bottle feature remove <bottle> <feature>
                var slug = c.Pos(3, "bottle name");
                var feature = c.Pos(4, "feature name");
                var r = c.Args[2] == "add"
                    ? await service.AddFeatureAsync(slug, feature, c.All("--option"), c.Cancel)
                    : await service.RemoveFeatureAsync(slug, feature, c.Cancel);
                Console.WriteLine(c.Args[2] == "add" ? $"Feature '{feature}' is on for '{slug}' only." : $"Feature '{feature}' is off for '{slug}'.");
                PrintRefresh(r);
                return 0;
            }
            case "delete":
            {
                var name = c.Pos(2, "bottle name");
                var settings = service.Get(name).Config.Settings;
                var game = c.Has("--with-game");
                if (game && !settings.IsMacOS) throw new BottleException("--with-game is for Mac games. A Windows game is deleted with its bottle, a Windows game from Steam in Steam.");
                if (!Confirmed(c, !settings.IsMacOS ? $"Delete bottle '{name}' and everything in it (including mods)?"
                    : game ? $"Delete '{name}' and the game itself?" : $"Delete Gamey's settings for '{name}'? The game stays installed.")) return 1;
                if (game)
                    Console.WriteLine(!await service.RemoveAppAsync(name, c.Cancel) ? "The game isn't installed."
                        : settings.Store == Core.Recipes.Stores.Steam ? "Steam asks to uninstall the game. Click Uninstall there." : "The game is in the Trash.");
                service.Delete(name);
                Console.WriteLine($"Deleted '{name}'.");
                return 0;
            }
            default: return Cli.Incomplete(c);
        }
    }

    /// <summary>Asks before something is lost. Only a clear yes counts; --yes answers it beforehand.</summary>
    private static bool Confirmed(CliContext c, string question)
    {
        if (c.Has("--yes")) return true;
        Console.Write(question + " [y/N] ");
        if (Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes") return true;
        Console.WriteLine("Cancelled, nothing was changed.");
        return false;
    }

    public static void PrintRefresh(BottleService.RefreshResult r)
    {
        Console.WriteLine($"{r.Bottle.Config.Name} ({r.Bottle.Slug}): settings taken from the recipe; the installed programs were kept.");
        if (r.Bottle.Config.ExtraFeatures.Count > 0)
            Console.WriteLine($"  this bottle's own features: {string.Join(", ", r.Bottle.Config.ExtraFeatures.Select(f => f.Options.Count > 0 ? $"{f.Name} [{string.Join(", ", f.Options)}]" : f.Name))}");
        if (r.Changes.Count == 0) Console.WriteLine("  nothing changed.");
        foreach (var c in r.Changes) Console.WriteLine($"  • {c}");
        if (r.Bottle.Config.RecipeCommit is { } commit)
            Console.WriteLine($"  It stays on the tested recipes from {commit}, so newer recipe changes don't reach it. To follow them, pick “Newest” under Versions in the Gamey app.");
        if (r.NeedsInit) Console.WriteLine($"  Some changes only apply once Wine is set up again:  gamey bottle init {r.Bottle.Slug}");
    }

    public static void Print(Bottle b)
    {
        Console.WriteLine($"{b.Config.Name} ({b.Slug}): {b.Status}");
        Console.WriteLine($"  folder: {b.Layout.Root}");
        var s = b.Config.Settings;
        if (s.Engine is not null) Console.WriteLine($"  engine: {s.Engine} build {EngineFingerprint.Short(s.EngineFingerprint ?? "????????")}");
    }

    private static int PrintWithNext(CliContext c, BottleService service, Bottle b)
    {
        Print(b);
        NextStep.Print(service, c.Recipes, b);
        return 0;
    }
}
