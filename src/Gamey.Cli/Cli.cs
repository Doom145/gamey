using Gamey.Cli.Commands;
using Gamey.Cli.Help;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Util;

namespace Gamey.Cli;

/// <summary>Finds the command the arguments name, and turns the problems people can fix into a message and exit code 1.</summary>
internal static class Cli
{
    public static async Task<int> RunAsync(CliContext c)
    {
        try { return await DispatchAsync(c); }
        catch (Exception ex) when (ex is BottleException or DownloadException or EngineBuildException) { Console.Error.WriteLine(ex.Message); return 1; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Gamey couldn't read or write a file: {ex.Message}"); return 1; }
        catch (OperationCanceledException) when (c.Cancel.IsCancellationRequested) { Console.Error.WriteLine("\nStopped."); return 130; }
    }

    private static async Task<int> DispatchAsync(CliContext c)
    {
        var args = c.Args;
        if (args.Length == 0) { Console.WriteLine(HelpText.Start); return 0; }
        // asking for help never runs the command
        if (args[0] == "help") return ShowHelp(args.Skip(1).ToArray());
        if (HelpText.Asked(args)) return ShowHelp(args.TakeWhile(a => a is not ("--help" or "-h")).ToArray());
        if (!IsCommand(args)) return Incomplete(c);

        switch (args[0], args.ElementAtOrDefault(1))
        {
            case ("home", _): return HomeCommands.Run(c);
            case ("lsp", _): return await EditorCommands.Lsp(c);
            case ("schema", "export"): return EditorCommands.SchemaExport();

            case ("recipe", "inspect"): return RecipeCommands.Inspect(c, c.Pos(2, "recipe name"), c.Has("--fits"));
            case ("recipe", "lock"): return RecipeCommands.Lock(c, c.Pos(2, "setup name"), c.OptOrNull("--note"));
            case ("recipe", "outdated"): return RecipeCommands.Outdated(c, c.Pos(2, "setup name"));
            case ("recipe", "bump"): return RecipeCommands.Bump(c, c.Pos(2, "setup name"), c.FirstFrom(3), c.Has("--latest"));
            case ("recipe", "status"): return RecipeCommands.Status(c, c.Has("--md"), c.Has("--json"));
            case ("recipe", "impact"): return RecipeCommands.Impact(c, c.FirstFrom(2), c.Has("--md"));
            case ("recipe", "update"): return await RecipeCommands.Update(c);
            case ("recipe", "source"): return RecipeCommands.Source(c, c.PosOrNull(2), c.OptOrNull("--branch"));
            case ("recipe", "fetch"): return await RecipeCommands.Fetch(c, c.Pos(2, "recipe name"));

            case ("engine", "build" or "status"): return await EngineCommands.Build(c, args[1]);
            case ("engine", { } verb): return await EngineCommands.Run(c, verb, c.Pos(2, "engine name"));
            case ("patch", { } verb): return await PatchCommands.Run(c, verb);
            case ("runtime", "get"): return await RuntimeCommands.Get(c, c.Pos(2, "runtime name"), c.OptOrNull("--version"));
            case ("runtime", "import"): return await RuntimeCommands.Import(c, c.Pos(2, "runtime name"), c.Pos(3, "disk image or folder"), c.OptOrNull("--version"));

            case ("test", { }): return await TestCommands.Run(c);
            case ("games", _): return GamesCommands.List(c, c.Has("--json"));
            case ("install", _): return await GamesCommands.Install(c, c.Pos(1, "game name"), c.OptOrNull("--via"));
            case ("steam", "stop"): return await SteamCommands.Stop(c);
            case ("steam", "open"): return c.Has("--mac") ? await SteamCommands.OpenMac(c) : await SteamCommands.Open(c, c.OptOrNull("--bottle"));
            case ("steam", _): return await SteamCommands.Show(c, c.Has("--json"));

            case ("store", _): return await GamesCommands.Store(c, c.Pos(1, "bottle name"));
            case ("run", _): return await RunCommands.Run(c);
            case ("start", _): return await RunCommands.Start(c, c.Pos(1, "bottle name"), c.PosOrNull(2));
            case ("programs", _): return RunCommands.Programs(c, c.Pos(1, "bottle name"), c.Has("--json"));
            case ("pin", _): return RunCommands.Pin(c, c.Pos(1, "bottle name"), c.Pos(2, "program number or name"), c.OptOrNull("--name"));
            case ("unpin", _): return RunCommands.Unpin(c, c.Pos(1, "bottle name"), c.Pos(2, "pinned program name"));
            case ("ps", _): return await ProcessCommands.List(c, c.Has("--kill"), c.Has("--dry-run"), c.Has("--json"));
            case ("stop", _) when c.Has("--all"): return await ProcessCommands.StopAll(c);
            case ("stop", _): return await ProcessCommands.Stop(c, c.Pos(1, "bottle name"));

            case ("debug", "list"): return DiagnosticsCommands.DebugList(c, c.PosOrNull(2), c.Has("--json"));
            case ("gpu-log", _): return await DiagnosticsCommands.GpuLog(c, c.OptOrNull("--last") ?? "30m", c.Has("--raw"), c.OptOrNull("--bottle"));
            case ("gpu-capture", _): return await DiagnosticsCommands.Capture(c, c.Pos(1, "bottle name"),
                int.TryParse(c.OptOrNull("--in"), out var secs) ? secs : 0, int.TryParse(c.OptOrNull("--ms"), out var ms) ? ms : 150, c.OptOrNull("--name"));
            case ("warmup", { }): return await WarmupCommands.Run(c);
            case ("bottle", { }): return await BottleCommands.Run(c);
            default: return Incomplete(c);
        }
    }

    /// <summary>Checked before anything runs, so that a typo is called a typo and not a missing argument.</summary>
    private static bool IsCommand(string[] args)
    {
        var option = args.Length < 2 || args[1].StartsWith("--");
        return args[0] == "home" && option   // `gamey home` is short for `gamey home show`
            || HelpText.Find(args) is { } e && (e.Name != "steam" || option);
    }

    private static int ShowHelp(string[] words)
    {
        if (HelpText.For(words) is { } text) { Console.WriteLine(text); return 0; }
        Console.Error.WriteLine(HelpText.Unknown(words));
        return 2;
    }

    /// <summary>Half a command ("gamey bottle") shows what it can be; one that doesn't exist says so. Exit code 2.</summary>
    public static int Incomplete(CliContext c)
    {
        if (HelpText.For(c.Args) is { } text) Console.WriteLine(text);
        else Console.Error.WriteLine(HelpText.Unknown(c.Args));
        return 2;
    }
}
