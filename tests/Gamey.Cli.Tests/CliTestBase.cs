using System.Text.Json.Nodes;
using Gamey.Cli;
using Gamey.Core.Bottles;
using Gamey.Core.Native;
using Gamey.Core.Storage;
using Gamey.Core.Tests.Bottles;
using Gamey.Core.Util;

// Commands print to the one console and read GAMEY_HOME, so these tests run one after the other.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Gamey.Cli.Tests;

public sealed record CliResult(int Exit, string Out, string Error)
{
    public JsonNode Json => JsonNode.Parse(Out)!;
}

/// <summary>Runs gamey commands in this process: temporary home and settings, a copy of the recipes, a fake Wine, no real processes.</summary>
public abstract class CliTestBase : BottleTestBase, IDisposable
{
    private readonly string? _home = Environment.GetEnvironmentVariable("GAMEY_HOME");
    protected string SettingsDir => Path.Combine(Home, "settings");
    protected List<WineProcInfo> Processes { get; } = [];
    protected List<int> Killed { get; } = [];
    protected bool KillWorks { get; set; } = true;

    protected List<string> Ran { get; } = [];
    private string MacSteamDir => Path.Combine(Home, "mac-steam");
    private string MacApps => Path.Combine(Home, "mac-apps");

    protected CliTestBase()
    {
        Environment.SetEnvironmentVariable("GAMEY_HOME", Home);
        // No test sees or opens the apps and the Steam of the Mac it runs on.
        NativeApps.Shared = new NativeApps
        {
            Folders = [MacApps], Steam = new MacSteam { Dir = MacSteamDir },
            Run = (file, args, _) => { Ran.Add(Path.GetFileName(file) + " " + string.Join(' ', args)); return Task.FromResult(new ProcResult(0, "", "")); },
        };
    }

    /// <summary>Steam for Mac with a downloaded game.</summary>
    protected void MacDownload(string appId, string name)
    {
        App(Path.Combine(MacApps, "Steam.app"), MacSteam.BundleId);
        App(Path.Combine(MacSteamDir, "steamapps", "common", name, "game.app"), "com.Company.ProductName");
        File.WriteAllText(Path.Combine(MacSteamDir, "steamapps", $"appmanifest_{appId}.acf"), $"\"appid\" \"{appId}\"\n\"name\" \"{name}\"\n\"StateFlags\" \"4\"\n\"installdir\" \"{name}\"\n\"SizeOnDisk\" \"5\"\n");

        static void App(string path, string id)
        {
            Directory.CreateDirectory(Path.Combine(path, "Contents", "MacOS"));
            File.WriteAllText(Path.Combine(path, "Contents", "Info.plist"), $"<plist><dict><key>CFBundleIdentifier</key><string>{id}</string><key>CFBundleExecutable</key><string>G</string></dict></plist>");
            File.WriteAllText(Path.Combine(path, "Contents", "MacOS", "G"), "");
        }
    }

    void IDisposable.Dispose()
    {
        Environment.SetEnvironmentVariable("GAMEY_HOME", _home);
        Dispose();
    }

    protected async Task<CliResult> Gamey(params string[] args)
    {
        var (o, e) = (Console.Out, Console.Error);
        using var so = new StringWriter();
        using var se = new StringWriter();
        Console.SetOut(so);
        Console.SetError(se);
        try
        {
            var exit = await Cli.RunAsync(new CliContext(args)
            {
                Settings = new SettingsStore(SettingsDir), Recipes = Recipes, MakeService = (_, _) => Service(),
                Scan = _ => Task.FromResult(Processes.ToList()),
                Kill = pids => { Killed.AddRange(pids); return Task.FromResult<IReadOnlyList<int>>(KillWorks ? Killed.ToList() : []); },
            });
            return new CliResult(exit, so.ToString(), se.ToString());
        }
        finally { Console.SetOut(o); Console.SetError(e); }
    }

    protected async Task<CliResult> Ok(params string[] args)
    {
        var r = await Gamey(args);
        Assert.True(r.Exit == 0, $"gamey {string.Join(' ', args)} → {r.Exit}\n{r.Out}\n{r.Error}");
        return r;
    }

    protected async Task<CliResult> Fails(string message, params string[] args)
    {
        var r = await Gamey(args);
        Assert.Equal(1, r.Exit);
        Assert.Contains(message, r.Error);
        return r;
    }

    /// <summary>A ready bottle 'g' whose recipe needs no engine.</summary>
    protected async Task Bottle(string name = "g")
    {
        WriteRecipe("plain", "name: Plain\nlaunch:\n  program: C:\\Game\\Game.exe\n  arguments:\n    - --own\n");
        await Ok("bottle", "create", name, "--recipe", "plain");
        Wine.Commands.Clear();
    }
}
