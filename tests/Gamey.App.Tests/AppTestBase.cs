using Avalonia.Threading;
using Gamey.App.Services;
using Gamey.App.ViewModels;
using Gamey.Core.Bottles;
using Gamey.Core.Native;
using Gamey.Core.Storage;
using Gamey.Core.Util;
using Gamey.Core.Tests.Bottles;

// NativeApps.Shared stands in for the whole Mac, so two tests at once would get in each other's way.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Gamey.App.Tests;

/// <summary>An empty Gamey folder with a stand-in for Wine, and the app's state on top of it.</summary>
public abstract class AppTestBase : BottleTestBase
{
    protected readonly string Settings = Directory.CreateTempSubdirectory("gamey-settings").FullName;

    /// <summary>What the stand-in for macOS was asked to run.</summary>
    protected readonly List<string> Ran = [];
    protected string MacSteamDir => Path.Combine(Home, "mac-steam");
    protected string MacApps => Path.Combine(Home, "mac-apps");
    protected bool MacSteamOpen;

    /// <summary>No test sees the apps and the Steam of the Mac it runs on.</summary>
    protected AppTestBase() => NativeApps.Shared = new NativeApps
    {
        Folders = [MacApps],
        Steam = new MacSteam { Dir = MacSteamDir },
        Run = (file, args, _) =>
        {
            lock (Ran) Ran.Add(Path.GetFileName(file) + " " + string.Join(' ', args));
            return Task.FromResult(new ProcResult(0, file.EndsWith("ps") && MacSteamOpen ? "/x/Contents/MacOS/steam_osx\n" : "", ""));
        },
    };

    protected static string MakeApp(string path, string bundleId)
    {
        Directory.CreateDirectory(Path.Combine(path, "Contents", "MacOS"));
        File.WriteAllText(Path.Combine(path, "Contents", "Info.plist"), $"<plist><dict><key>CFBundleIdentifier</key><string>{bundleId}</string><key>CFBundleExecutable</key><string>G</string></dict></plist>");
        File.WriteAllText(Path.Combine(path, "Contents", "MacOS", "G"), "");
        return path;
    }

    /// <summary>Steam for Mac, signed in, with a downloaded game.</summary>
    protected void MacDownload(string appId, string name, long size)
    {
        MakeApp(Path.Combine(MacApps, "Steam.app"), MacSteam.BundleId);
        Directory.CreateDirectory(Path.Combine(MacSteamDir, "config"));
        File.WriteAllText(Path.Combine(MacSteamDir, "config", "loginusers.vdf"), "\"users\" { \"76561190000000000\" { } }");
        MakeApp(Path.Combine(MacSteamDir, "steamapps", "common", name, "game.app"), "com.Company.ProductName");
        File.WriteAllText(Path.Combine(MacSteamDir, "steamapps", $"appmanifest_{appId}.acf"), $"\"appid\" \"{appId}\"\n\"name\" \"{name}\"\n\"StateFlags\" \"4\"\n\"installdir\" \"{name}\"\n\"SizeOnDisk\" \"{size}\"\n");
    }

    protected SettingsStore Store(string? home)
    {
        var store = new SettingsStore(Settings);
        if (home is not null) { var s = store.Load(); s.Home = home; store.Save(s); }
        return store;
    }

    protected ShellViewModel Shell(string? home = null, bool wine = true) => new(new Workspace(Recipes, Store(home ?? Home),
        (h, root) => new BottleService(h, root, Wine, new WineLocator(h, key => key == "GAMEY_WINE" && wine ? FakeWineProgram : null))));

    protected void SignIntoSteam()
    {
        var steam = SharedSteam.Dir(Home);
        Directory.CreateDirectory(Path.Combine(steam, "config"));
        File.WriteAllText(Path.Combine(steam, "steam.exe"), "");
        File.WriteAllText(Path.Combine(steam, "config", "loginusers.vdf"), "\"users\" { \"76561190000000000\" { } }");
    }

    protected void Download(string appId, string name, long size)
    {
        var apps = Directory.CreateDirectory(Path.Combine(SharedSteam.Dir(Home), "steamapps")).FullName;
        File.WriteAllText(Path.Combine(apps, $"appmanifest_{appId}.acf"), $"\"appid\" \"{appId}\"\n\"name\" \"{name}\"\n\"StateFlags\" \"4\"\n\"installdir\" \"{name}\"\n\"SizeOnDisk\" \"{size}\"\n");
        Directory.CreateDirectory(Path.Combine(apps, "common", name));
    }

    protected static async Task Until(Func<bool> done, Func<string>? state = null)
    {
        for (var i = 0; i < 600 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.True(done(), $"It didn't happen within 12 seconds. {state?.Invoke()}");
    }

    protected static GameItem Game(ShellViewModel shell, string id) => shell.All.Single(g => g.Id == id);

    /// <summary>With nothing installed on the test machine the setup would step in; these tests are about what comes after it.</summary>
    protected static void OpenPage(ShellViewModel shell, string id) => shell.OpenGame(Game(shell, id));
}
