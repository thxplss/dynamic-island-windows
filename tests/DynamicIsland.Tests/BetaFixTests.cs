using System.IO;
using System.IO.Compression;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

/// <summary>What the 2.3.0 beta testers found: the timer's pause, ZIP archives.</summary>
public class BetaFixTests
{
    [Fact]
    public void Pausing_a_timer_keeps_the_time_left()
    {
        var t = new TimerService();
        t.SetKind(TimerKind.Timer);
        t.SetDuration(TimeSpan.FromMinutes(2));
        t.Start();
        Thread.Sleep(1200);
        t.Pause();
        Assert.InRange(t.Remaining.TotalSeconds, 110, 119.5);   // not back to 2:00
        t.Start();
        Assert.InRange(t.Remaining.TotalSeconds, 110, 119.5);
    }

    private static string NewDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "atoll-zip-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void A_zip_keeps_empty_folders_and_a_folder_name_with_a_dot()
    {
        var root = NewDir();
        try
        {
            var project = Path.Combine(root, "my.project");
            Directory.CreateDirectory(Path.Combine(project, "empty"));
            File.WriteAllText(Path.Combine(project, "a.txt"), "a");
            var zip = FileDropActions.Zip([project]);
            Assert.Equal("my.project.zip", Path.GetFileName(zip));
            using var a = ZipFile.OpenRead(zip);
            Assert.Contains(a.Entries, e => e.FullName.Replace('\\', '/') == "my.project/a.txt");
            Assert.Contains(a.Entries, e => e.FullName.Replace('\\', '/') == "my.project/empty/");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Two_files_of_one_name_get_two_names_and_an_old_date_is_no_error()
    {
        var root = NewDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "x")); Directory.CreateDirectory(Path.Combine(root, "y"));
            var one = Path.Combine(root, "x", "same.txt"); var two = Path.Combine(root, "y", "same.txt");
            File.WriteAllText(one, "first"); File.WriteAllText(two, "second");
            File.SetLastWriteTime(two, new DateTime(1979, 1, 1));
            var zip = FileDropActions.Zip([one, two]);
            using var a = ZipFile.OpenRead(zip);
            Assert.Equal(2, a.Entries.Count);
            Assert.Equal(2, a.Entries.Select(e => e.Name).Distinct().Count());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_failed_zip_leaves_nothing_behind()
    {
        var root = NewDir();
        try
        {
            var locked = Path.Combine(root, "locked.txt");
            File.WriteAllText(locked, "data");
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.ThrowsAny<IOException>(() => FileDropActions.Zip([locked]));
            Assert.Empty(Directory.GetFiles(root, "*.zip*"));
        }
        finally { Directory.Delete(root, true); }
    }
}
