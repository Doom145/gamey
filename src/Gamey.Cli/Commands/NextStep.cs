using Gamey.Core.Bottles;
using Gamey.Core.Engines;

namespace Gamey.Cli.Commands;

/// <summary>What to type next to get a bottle from where it is to a running game.</summary>
internal static class NextStep
{
    public static void Print(BottleService service, string recipes, Bottle b)
    {
        Console.WriteLine();
        foreach (var line in For(service, recipes, b)) Console.WriteLine(line);
    }

    public static IReadOnlyList<string> For(BottleService service, string recipes, Bottle b)
    {
        var s = b.Config.Settings;
        switch (b.Status)
        {
            case BottleStatus.NeedsEngine:
                return
                [
                    "Next: build the Wine this game needs (its \"engine\"). It takes a while; you can stop and go on later.",
                    $"  1. gamey engine prepare {s.Engine}",
                    $"  2. gamey engine build --bottle {b.Slug}",
                    $"  3. gamey bottle init {b.Slug}",
                    "Or use a Wine you already have: set GAMEY_WINE=/path/to/wine, then do step 3.",
                ];
            case BottleStatus.NeedsRuntime:
                var missing = new RuntimeFetcher(service.Home, recipes).Missing(s.Runtimes);
                return
                [
                    "Next: get the parts that Gamey may not download for you.",
                    .. missing.Select((m, i) => $"  {i + 1}. gamey runtime get {m.Name} --version {m.Version}"),
                    $"  {missing.Count + 1}. gamey bottle init {b.Slug}",
                ];
            case BottleStatus.NeedsWine:
                return ["Next: Wine wasn't found. Install it or set GAMEY_WINE=/path/to/wine, then:", $"  gamey bottle init {b.Slug}"];
            case BottleStatus.Failed:
                return [$"Setting up Wine failed. The reason is in {b.Layout.InitLog}", "Once that is fixed, try again:", $"  gamey bottle init {b.Slug}"];
            case BottleStatus.Ready when s.IsMacOS && service.MacAppAsync(b).GetAwaiter().GetResult() is null:
                return ["Next: get the game from its store, then start it.", $"  1. gamey store {b.Slug}", $"  2. gamey start {b.Slug}"];
            case BottleStatus.Ready when BottleSetup.NeedsInstaller(b):
                return ["Next: install the launcher (its window opens), then start it.", $"  1. gamey bottle setup {b.Slug}", $"  2. gamey start {b.Slug}"];
            case BottleStatus.Ready:
                return ["Ready. Start it with:", $"  gamey start {b.Slug}"];
            default:
                return [$"Next: set Wine up:", $"  gamey bottle init {b.Slug}"];
        }
    }
}
