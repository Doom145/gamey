using Gamey.Core.Bottles;
using Gamey.Core.Storage;
using Xunit;

namespace Gamey.Core.Tests.Storage;

public class StorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-storage").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class FakeProbe(VolumeInfo info) : IVolumeProbe
    {
        public VolumeInfo Probe(string existingPath) => info;
    }

    private static readonly VolumeInfo Good = new("apfs", false, true, false, "Fake");

    [Fact]
    public void Settings_round_trip()
    {
        var store = new SettingsStore(_dir);
        Assert.Null(store.Load().Home);
        store.Save(new GameySettings { Home = "/Volumes/Games/Gamey" });
        Assert.Equal("/Volumes/Games/Gamey", new SettingsStore(_dir).Load().Home);
    }

    [Fact]
    public void Env_beats_saved_setting_beats_default()
    {
        var store = new SettingsStore(_dir);
        Assert.Equal(StorageLocation.DefaultHome(), StorageLocation.Resolve(store, _ => null));
        store.Save(new GameySettings { Home = "/saved/place" });
        Assert.Equal("/saved/place", StorageLocation.Resolve(store, _ => null));
        Assert.Equal("/from/env", StorageLocation.Resolve(store, k => k == "GAMEY_HOME" ? "/from/env" : null));
    }

    [Fact]
    public void A_first_start_is_when_nothing_was_ever_chosen()
    {
        var store = new SettingsStore(_dir);
        Assert.True(StorageLocation.NeedsChoice(store, _ => null));
        Assert.False(StorageLocation.NeedsChoice(store, k => k == "GAMEY_HOME" ? "/from/env" : null));   // chosen through the environment
        store.Save(new GameySettings { RecipeSource = "https://example.org/r.git" });                   // other settings alone don't count
        Assert.True(StorageLocation.NeedsChoice(store, _ => null));
        store.Save(new GameySettings { Home = "/Volumes/Games/Gamey" });
        Assert.False(StorageLocation.NeedsChoice(store, _ => null));
    }

    [Fact]
    public void Free_space_is_told_for_a_folder_that_does_not_exist_yet()
    {
        Assert.True(StorageLocation.FreeBytes(_dir) > 0);
        Assert.True(StorageLocation.FreeBytes(Path.Combine(_dir, "not", "there", "yet")) > 0);   // the nearest existing parent's drive
    }

    [Fact]
    public void Good_folder_has_no_problems_and_is_created()
    {
        var home = Path.Combine(_dir, "Gamey");
        Assert.Empty(StorageLocation.Problems(home, new FakeProbe(Good)));
        Assert.Equal(home, StorageLocation.EnsureUsable(home, new FakeProbe(Good)));
        Assert.True(Directory.Exists(home));
    }

    [Fact]
    public void Unplugged_drive_is_reported_and_nothing_is_created()
    {
        var home = "/Volumes/DefinitelyNotConnected-" + Guid.NewGuid().ToString("N") + "/Gamey";
        var p = Assert.Single(StorageLocation.Problems(home, new FakeProbe(Good)));
        Assert.Contains("isn't connected", p);
        Assert.Throws<BottleException>(() => StorageLocation.EnsureUsable(home, new FakeProbe(Good)));
        Assert.False(Directory.Exists(home));
    }

    [Fact]
    public void Only_a_folder_with_a_drive_mounted_on_it_counts_as_one()
    {
        // an unplugged drive can leave its /Volumes folder behind; that folder is on the Mac's own disk like its parent
        Assert.True(StorageLocation.IsMountPoint("/"));
        Assert.False(StorageLocation.IsMountPoint(_dir));
    }

    [Fact]
    public void A_folder_that_cannot_be_created_is_a_readable_error()
    {
        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserExecute);   // like an unplugged drive's leftover folder: no write
        try
        {
            var ex = Assert.Throws<BottleException>(() => StorageLocation.EnsureUsable(Path.Combine(locked, "Gamey"), new FakeProbe(Good)));
            Assert.Contains("can't use the storage folder", ex.Message);
        }
        finally { File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void Missing_parent_is_not_created()
    {
        var home = Path.Combine(_dir, "no-such-parent", "Gamey");
        Assert.Contains("doesn't exist", Assert.Single(StorageLocation.Problems(home, new FakeProbe(Good))));
        Assert.False(Directory.Exists(Path.Combine(_dir, "no-such-parent")));
    }

    [Theory]
    [InlineData("exfat", false, true, false, "formatted as 'exfat'")]
    [InlineData("apfs", true, true, false, "case-sensitive")]
    [InlineData("apfs", false, false, false, "read-only")]
    [InlineData("apfs", false, true, true, "Network")]
    public void Unsuitable_drives_are_explained(string fs, bool cs, bool writable, bool network, string expected)
    {
        var home = Path.Combine(_dir, "Gamey");
        var problems = StorageLocation.Problems(home, new FakeProbe(new VolumeInfo(fs, cs, writable, network, "X")));
        Assert.Contains(problems, p => p.Contains(expected));
    }

    [Fact]
    public void Icloud_and_relative_paths_are_refused()
    {
        Assert.Contains("iCloud", string.Join(" ", StorageLocation.Problems("/Users/x/Library/Mobile Documents/com~apple~CloudDocs/Gamey", new FakeProbe(Good))));
        Assert.Contains("full path", Assert.Single(StorageLocation.Problems("relative/Gamey", new FakeProbe(Good))));
    }

    [Fact]
    public void Real_diskutil_probe_reads_this_volume()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var v = new DiskutilVolumeProbe().Probe(_dir);
        Assert.False(string.IsNullOrEmpty(v.FileSystem));
        Assert.True(v.Writable);
        Assert.DoesNotContain(StorageLocation.Problems(Path.Combine(_dir, "Gamey")), p => p.Contains("read-only"));
    }

    [Fact]
    public void Only_drives_a_person_can_use_are_offered()
    {
        Assert.Equal(["/Volumes/Games", "/Volumes/My (old) Drive"], StorageLocation.ParseMounts("""
            /dev/disk3s1s1 on / (apfs, sealed, local, read-only, journaled)
            /dev/disk3s3 on /Volumes/Recovery (apfs, local, journaled, nobrowse)
            //me@Tower._smb._tcp.local/Data on /Volumes/Data (smbfs, nodev, nosuid, mounted by me)
            /dev/disk9s1 on /Volumes/Some Installer (hfs, local, nodev, nosuid, read-only, noowners)
            /dev/disk7s1 on /Volumes/Games (apfs, local, nodev, nosuid, journaled, noowners)
            /dev/disk8s1 on /Volumes/My (old) Drive (apfs, local, nodev, nosuid, journaled)
            """));
    }
}
