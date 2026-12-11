using System.IO.Compression;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

public class BackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rsc-backup-" + Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(_root, "data");

    public BackupTests() { Directory.CreateDirectory(Path.Combine(Data, "Schedules")); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private void Seed(string settings = "{\"StationName\":\"A\"}")
    {
        File.WriteAllText(Path.Combine(Data, "settings.json"), settings);
        File.WriteAllText(Path.Combine(Data, "program.json"), "{\"Clocks\":[]}");
        File.WriteAllBytes(Path.Combine(Data, "library.db"), new byte[] { 1, 2, 3, 4 });
        File.WriteAllText(Path.Combine(Data, "Schedules", "2026-12-08.json"), "{}");
        File.WriteAllText(Path.Combine(Data, "nowplaying.txt"), "not part of a backup");
    }

    [Fact]
    public void A_backup_holds_the_data_files_and_a_marker_but_not_scratch_files()
    {
        Seed();
        var zip = Path.Combine(_root, "b" + BackupService.Extension);
        var info = BackupService.Create(Data, zip, "Radio Station Console");

        Assert.Equal(4, info.Files);
        var names = ZipFile.OpenRead(zip).Entries.Select(e => e.FullName).ToList();
        Assert.Contains("settings.json", names);
        Assert.Contains("library.db", names);
        Assert.Contains("Schedules/2026-12-08.json", names);
        Assert.DoesNotContain("nowplaying.txt", names);
        Assert.Equal("Radio Station Console", BackupService.Inspect(zip)?.AppName);
    }

    [Fact]
    public void A_restore_is_staged_and_only_swapped_in_at_the_next_start()
    {
        Seed("{\"StationName\":\"Old\"}");
        var zip = Path.Combine(_root, "old" + BackupService.Extension);
        BackupService.Create(Data, zip, "Radio Station Console");

        File.WriteAllText(Path.Combine(Data, "settings.json"), "{\"StationName\":\"New\"}");
        File.Delete(Path.Combine(Data, "program.json"));

        int staged = BackupService.StageRestore(Data, zip);
        Assert.Equal(4, staged);
        Assert.Contains("New", File.ReadAllText(Path.Combine(Data, "settings.json")));     // running data untouched until restart
        Assert.True(BackupService.HasPendingRestore(Data));

        Assert.True(BackupService.ApplyPendingRestore(Data, "Radio Station Console"));

        Assert.Contains("Old", File.ReadAllText(Path.Combine(Data, "settings.json")));
        Assert.True(File.Exists(Path.Combine(Data, "program.json")));
        Assert.True(File.Exists(Path.Combine(Data, "Schedules", "2026-12-08.json")));
        Assert.False(BackupService.HasPendingRestore(Data));
        Assert.Single(Directory.GetFiles(Data, "before-restore-*" + BackupService.Extension));   // what was replaced is kept
    }

    [Fact]
    public void A_restore_keeps_the_replaced_data_in_a_safety_backup()
    {
        Seed("{\"StationName\":\"Old\"}");
        var zip = Path.Combine(_root, "old" + BackupService.Extension);
        BackupService.Create(Data, zip, "Radio Station Console");
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{\"StationName\":\"Precious\"}");

        BackupService.StageRestore(Data, zip);
        BackupService.ApplyPendingRestore(Data, "Radio Station Console");

        var safety = Directory.GetFiles(Data, "before-restore-*" + BackupService.Extension).Single();
        using var z = ZipFile.OpenRead(safety);
        using var r = new StreamReader(z.GetEntry("settings.json")!.Open());
        Assert.Contains("Precious", r.ReadToEnd());
    }

    [Fact]
    public void Files_that_are_not_our_backups_are_refused()
    {
        var bogus = Path.Combine(_root, "bogus.zip");
        using (var z = ZipFile.Open(bogus, ZipArchiveMode.Create)) z.CreateEntry("hello.txt");
        Assert.Null(BackupService.Inspect(bogus));
        Assert.Throws<InvalidDataException>(() => BackupService.StageRestore(Data, bogus));

        var notZip = Path.Combine(_root, "text.txt");
        File.WriteAllText(notZip, "hi");
        Assert.Null(BackupService.Inspect(notZip));
    }

    [Fact]
    public void A_backup_with_path_tricks_cannot_write_outside_the_pending_folder()
    {
        var evil = Path.Combine(_root, "evil" + BackupService.Extension);
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("backup.json").Open())) w.Write("{\"AppName\":\"x\",\"CreatedAt\":\"2026-01-01T00:00:00\",\"Files\":1}");
            using (var w = new StreamWriter(z.CreateEntry("../outside.txt").Open())) w.Write("pwned");
        }
        Assert.Throws<InvalidDataException>(() => BackupService.StageRestore(Data, evil));
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(Data, "outside.txt")));
    }

    [Fact]
    public void Unknown_files_inside_a_backup_are_ignored()
    {
        var odd = Path.Combine(_root, "odd" + BackupService.Extension);
        using (var z = ZipFile.Open(odd, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("backup.json").Open())) w.Write("{\"AppName\":\"x\",\"CreatedAt\":\"2026-01-01T00:00:00\",\"Files\":2}");
            using (var w = new StreamWriter(z.CreateEntry("settings.json").Open())) w.Write("{}");
            using (var w = new StreamWriter(z.CreateEntry("run.exe").Open())) w.Write("MZ");
        }
        Assert.Equal(1, BackupService.StageRestore(Data, odd));
        BackupService.ApplyPendingRestore(Data, "x");
        Assert.False(File.Exists(Path.Combine(Data, "run.exe")));
    }
}
