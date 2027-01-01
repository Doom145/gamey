using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;
using Gamey.Core.Util;

namespace Gamey.Cli.Commands;

/// <summary>Recipes: inspecting, locking, versions, updates.</summary>
internal static class RecipeCommands
{
    public static int Inspect(CliContext c, string name, bool fits)
    {
        var file = Path.Combine(c.Recipes, name + ".yml");
        var resolver = new RecipeResolver(c.Recipes);
        var r = resolver.ResolveSetup(name) ?? throw new BottleException($"There is no recipe called '{name}' in {c.Recipes}.");
        if (fits) return Fits(name, r, resolver);

        Console.WriteLine($"Recipe: {name}");
        Terminal.Wip(WorkInProgress.Read(file));
        if (r.IsMacOS || r.Store is not null)
            Console.WriteLine($"Platform: {r.Platform}" + (r.Store is { } store ? $", from {Stores.Find(store.Name)?.Title}{(store.AppId is null ? "" : $" ({store.AppId})")}" : ""));
        if (r.Engine is not null)
        {
            var fp = r.EngineFingerprint;
            Console.WriteLine($"Engine: {r.Engine}" + (fp is null ? "  (can't be worked out – see problems below)" : $"  build {EngineFingerprint.Short(fp)}"));
            if (fp is not null)
            {
                var built = new EngineStore(StorageLocation.Resolve(c.Settings)).IsBuilt(r.Engine, fp);
                Console.WriteLine($"        {(built ? "built" : "not built yet")}");
            }
        }
        if (r.Features.Count > 0)
            Console.WriteLine("Features: " + string.Join(", ", r.Features.Select(f => f.Options.Count == 0 ? f.Name : $"{f.Name} [{string.Join(", ", f.Options)}]")));
        if (r.LockTested is not null)
            Console.WriteLine(r.ChangedSinceTested ? $"Tested: {r.LockTested}, but {r.UntestedChanges.Count} shared thing(s) changed since (see below)" : $"Tested: {r.LockTested}, nothing shared changed since");
        if (r.Patches.Count > 0)
        {
            Console.WriteLine("Patches, in the order they are applied:");
            foreach (var (p, i) in r.Patches.Select((p, i) => (p, i + 1)))
                Console.WriteLine($"  {i}. {p.Name}  — {p.RequestedBy}{(p.AddedAsDependency ? " (added because another patch comes after it)" : "")}");
        }
        foreach (var rt in r.Runtimes) Console.WriteLine($"Runtime: {rt.Name} {rt.Version}" + (rt.Options.Count > 0 ? $" [{string.Join(", ", rt.Options)}]" : ""));

        Console.WriteLine("Settings (value  ← where it comes from):");
        foreach (var e in r.Effective.Where(e => !e.Path.StartsWith("engine") && !e.Path.StartsWith("runtimes.")))
            foreach (var v in e.Values)
                Console.WriteLine($"  {e.Path,-46} {v.Display,-40} ← {Path.GetFileName(v.File)}:{v.Line}");

        foreach (var d in r.Diagnostics)
            Console.WriteLine($"{(d.Severity == Severity.Error ? "✖" : "⚠")} {Path.GetFileName(d.File)}:{d.Line}  {d.Message}" + (d.Hint is null ? "" : $"\n      {d.Hint}"));
        return r.HasErrors ? 1 : 0;
    }

    public static int Fits(string name, ResolveResult r, RecipeResolver resolver)
    {
        var game = string.Join(", ", new[] { r.GameProgram, string.Join("/", r.GameEngine), string.Join("/", r.GraphicsApi), r.Get("wine.sync") }.Where(x => !string.IsNullOrEmpty(x)));
        Console.WriteLine($"Features for {name}" + (game.Length > 0 ? $"  ({game})" : "") + ":");
        Console.WriteLine("  ● used here   ○ fits, not used   ✕ for something else (a warning if used)\n");
        foreach (var f in resolver.FeatureFits(r).OrderBy(f => f.Mismatch is null ? 0 : 1).ThenBy(f => f.Used ? 0 : 1).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            var mark = f.Mismatch is not null ? "✕" : f.Used ? "●" : "○";
            Console.WriteLine($"  {mark} {f.Name,-24} v{f.Version?.ToString() ?? "?",-3} {f.Scope ?? "(no scope)"}");
            if (f.Mismatch is not null) Console.WriteLine($"      {f.Mismatch}");
            foreach (var o in f.Options)
                Console.WriteLine($"      {(o.Mismatch is not null ? "✕" : o.Used ? "●" : "○")} option {o.Name,-16} {o.Scope}" + (o.Mismatch is null ? "" : $"  – {o.Mismatch}"));
        }
        return 0;
    }

    /// <summary>After a bottle is made or refreshed: features that may be for another game, and shared fixes changed since its setup was tested.</summary>
    public static void PrintFitAndTested(CliContext c, Bottle bottle)
    {
        if (new RecipeResolver(c.Recipes).ResolveSetup(bottle.Config.Recipe, bottle.Config.ExtraFeatures) is not { } r) return;
        foreach (var d in r.Diagnostics.Where(d => d.Severity == Severity.Warning && (d.Message.Contains("may not fit this game") || d.Message.StartsWith(RecipeResolver.LockWarningStart))))
            Console.WriteLine($"⚠ {d.Message}" + (d.Hint is null ? "" : $"\n      {d.Hint}"));
    }

    public static int Lock(CliContext c, string name, string? note)
    {
        var r = new RecipeResolver(c.Recipes).ResolveSetup(name) ?? throw new BottleException($"There is no setup called '{name}' in {c.Recipes}.");
        if (r.HasErrors) throw new BottleException($"'{name}' has problems, so it can't be locked – run  gamey recipe inspect {name}");
        var lockPath = RecipeLock.PathFor(c.Recipes, name);
        if (note is null && File.Exists(lockPath) && RecipeLock.Read(File.ReadAllText(lockPath), out _) is { } old) note = old.Note;
        var snapshot = RecipeLock.Take(r);
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        File.WriteAllText(lockPath, RecipeLock.Write(name, snapshot, DateTime.Now.ToString("yyyy-MM-dd"), note));
        Console.WriteLine(r.ChangedSinceTested
            ? $"Locked {name}: it is now recorded as tested with\n  " + string.Join("\n  ", r.UntestedChanges)
            : $"Locked {name} ({snapshot.Features.Count} features, {snapshot.Patches.Count} patches) → {Path.GetRelativePath(c.Recipes, lockPath)}");
        return 0;
    }

    public static int Outdated(CliContext c, string setup)
    {
        IReadOnlyList<VersionRow> rows;
        try { rows = RecipeVersions.Outdated(c.Recipes, setup); }
        catch (InvalidOperationException ex) { throw new BottleException(ex.Message); }
        Console.WriteLine($"{"feature",-28} {"locked",-8} {"wanted",-8} {"latest",-8}");
        foreach (var r in rows)
        {
            var note = r.ContentChanged ? "  changed without a new version" : r.Behind ? "  newer within range" : r.BlockedByRange ? "  newer outside the recipe's range" : "";
            Console.WriteLine($"{r.Name,-28} {r.Locked?.ToString() ?? "-",-8} {r.Wanted?.ToString() ?? "-",-8} {r.Latest?.ToString() ?? "-",-8}{note}");
        }
        var behind = rows.Count(r => r.Behind);
        Console.WriteLine(behind > 0 ? $"\n{behind} can move. Try it:  gamey recipe bump {setup}   then play-test and  gamey recipe lock {setup}" : "\nNothing newer within the recipe's ranges.");
        return 0;
    }

    public static int Bump(CliContext c, string setup, string? target, bool latest)
    {
        string? feature = target; FixVersion? version = null;
        if (target is not null && target.Contains('@'))
        {
            var parts = target.Split('@', 2);
            feature = parts[0];
            if (!FixVersion.TryParse(parts[1], out var v)) throw new BottleException($"'{parts[1]}' isn't a version like 1.2.");
            version = v;
        }
        IReadOnlyList<string> moves;
        try { moves = RecipeVersions.Bump(c.Recipes, setup, feature, version, latest); }
        catch (InvalidOperationException ex) { throw new BottleException(ex.Message); }
        if (moves.Count == 0) { Console.WriteLine($"Nothing to bump in {setup}" + (latest ? "." : " within the recipe's ranges (try --latest, or name a version: <feature>@<version>)."));  return 0; }
        foreach (var m in moves) Console.WriteLine("  " + m);
        Console.WriteLine($"{setup}'s lock now names these versions, marked untested. Refresh your bottle to try them (gamey bottle refresh <bottle>), then:  gamey recipe lock {setup} --note \"what you tested\"\nThen commit and open a pull request.");
        return 0;
    }

    public static int Status(CliContext c, bool markdown, bool json)
    {
        var all = RecipeVersions.Status(c.Recipes);
        if (json) { Console.WriteLine(StatusJson.Write(StatusJson.RecipeStatus(all))); return 0; }
        static string Words(SetupStatus s) => s.State switch
        {
            PlaytestState.Tested => "play-tested",
            PlaytestState.ChangedSinceTested => "changed since tested",
            PlaytestState.BumpedUntested => "bumped, not played yet",
            PlaytestState.NotLocked => "not locked",
            _ => "broken",
        } + (s.IsWip ? " (wip)" : "");
        static string When(SetupStatus s) => s.Tested is null || s.Tested == RecipeVersions.BumpedTested ? "-" : s.Tested;
        if (markdown)
        {
            Console.WriteLine("| Setup | Game | State | Tested | Note |\n|---|---|---|---|---|");
            foreach (var s in all) Console.WriteLine($"| {s.Setup} | {s.Game} | {Words(s)} | {When(s)} | {(s.Note ?? "").Replace("|", "\\|")} |");
            foreach (var s in all.Where(s => s.Changes.Count > 0 || s.Problems.Count > 0))
            {
                Console.WriteLine($"\n### {s.Setup}: {Words(s)}");
                foreach (var p in s.Problems) Console.WriteLine($"- {p}");
                foreach (var change in s.Changes) Console.WriteLine($"- [ ] {change}");
            }
            return 0;
        }
        Console.WriteLine($"{"setup",-24} {"game",-28} {"state",-30} tested");
        foreach (var s in all)
        {
            Console.WriteLine($"{s.Setup,-24} {s.Game,-28} {Words(s),-30} {When(s)}");
            foreach (var p in s.Problems) Console.WriteLine($"    ! {p}");
            foreach (var change in s.Changes) Console.WriteLine($"    - {change}");
        }
        int Count(PlaytestState st) => all.Count(s => s.State == st && !s.IsWip);
        Console.WriteLine($"\n{Count(PlaytestState.Tested)} play-tested, {Count(PlaytestState.ChangedSinceTested)} changed since tested, {Count(PlaytestState.BumpedUntested)} bumped, "
            + $"{Count(PlaytestState.NotLocked)} not locked, {Count(PlaytestState.Broken)} broken; {all.Count(s => s.IsWip)} work in progress.");
        if (all.Any(s => !s.IsWip && s.State is PlaytestState.ChangedSinceTested or PlaytestState.BumpedUntested))
            Console.WriteLine("After play-testing one:  gamey recipe lock <setup> --note \"what you tested\"");
        return 0;
    }

    public static int Impact(CliContext c, string? only, bool markdown)
    {
        var items = RecipeVersions.Impact(c.Recipes, only);
        if (items.Count == 0) { Console.WriteLine("An update would change nothing" + (only is null ? "." : $" for {only}.")); return 0; }
        foreach (var i in items)
        {
            var what = i.ContentChangedWithoutBump ? $"{i.Name}: changed without a new version (still {i.To}), so the version should go up"
                : $"{i.Name} {i.From} → {i.To} ({(i.Major ? "major" : "minor")})";
            if (markdown) { Console.WriteLine($"### {what}"); foreach (var s in i.Setups) Console.WriteLine($"- [ ] {s}"); Console.WriteLine(); }
            else Console.WriteLine($"{what}\n    would reach: {string.Join(", ", i.Setups)}");
        }
        if (!markdown) Console.WriteLine("\nFor each: gamey recipe bump <setup> <feature>, play-test, gamey recipe lock <setup>");
        return 0;
    }

    public static async Task<int> Fetch(CliContext c, string name)
    {
        var r = new RecipeResolver(c.Recipes).ResolveSetup(name) ?? throw new BottleException($"There is no recipe called '{name}'.");
        if (r.HasErrors) throw new BottleException($"Recipe '{name}' has problems – run  gamey recipe inspect {name}");
        if (r.Downloads.Count == 0) { Console.WriteLine("This recipe has nothing to download."); return 0; }
        var got = await SetupDownloads.FetchAsync(c.Home(), r.Downloads, (s, d, t) => Terminal.Download(d, t));
        Console.Error.WriteLine();
        foreach (var (step, path) in got)
            Console.WriteLine($"✔ {step.As}  ({new FileInfo(path).Length:N0} bytes)  sha256 {(string.IsNullOrWhiteSpace(step.Sha256) ? Hashing.Sha256File(path) + "  (not pinned)" : "matches the recipe")}\n    {path}");
        return 0;
    }

    public static async Task<int> Update(CliContext c)
    {
        var where = RecipeLocation.Find();
        if (!where.Updatable)
        {
            Console.WriteLine($"The recipes in use are your own folder ({where.Path}, {where.Origin}); Gamey doesn't update it. Use git there.");
            return 0;
        }
        var settings = c.Settings.Load();
        var u = new RecipeUpdater();
        var r = await u.UpdateAsync(settings.RecipeSource, settings.RecipeBranch, Console.WriteLine, c.Cancel);
        Console.WriteLine(r.Summary);
        var mine = await u.LocalChangesAsync(c.Cancel);
        if (mine.Count > 0) Console.WriteLine($"Your own edits (kept): {string.Join(", ", mine)}");
        Console.WriteLine($"Recipes: {u.RecipesDir}");
        return 0;
    }

    public static int Source(CliContext c, string? url, string? branch)
    {
        var store = c.Settings;
        var s = store.Load();
        if (url is not null)
        {
            var own = url == "default" || RecipeUpdater.IsOwn(url);
            (s.RecipeSource, s.RecipeBranch) = (own ? null : RecipeUpdater.Normalize(url), branch);
            store.Save(s);
        }
        Console.WriteLine($"Recipe source: {(string.IsNullOrEmpty(s.RecipeSource) ? (RecipeUpdater.DefaultSource + " (default)") : s.RecipeSource)}, branch {s.RecipeBranch ?? RecipeUpdater.DefaultBranch}");
        var where = RecipeLocation.Find();
        if (url is not null) Console.WriteLine("Get them with:  gamey recipe update");
        Console.WriteLine($"Recipes in use: {where.Path} ({(where.Missing ? "not downloaded yet" : where.Origin)})");
        return 0;
    }
}
