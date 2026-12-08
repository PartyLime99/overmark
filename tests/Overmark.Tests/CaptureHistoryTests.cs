using Overmark.Capture;

namespace Overmark.Tests;

public sealed class CaptureHistoryTests : IDisposable
{
    private static readonly DateTime Today = DateTime.Today.AddHours(10);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "OvermarkTests", Guid.NewGuid().ToString("N"));

    public CaptureHistoryTests() => Directory.CreateDirectory(_folder);

    private string HistoryPath => Path.Combine(_folder, "history.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Lists_the_days_captures_newest_first()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("a.png", Today));
        history.Add(Record("b.png", Today.AddMinutes(5)));
        history.Add(Record("old.png", Today.AddDays(-1)));

        var today = history.TakenSince(Today);

        Assert.Equal(["b.png", "a.png"], today.Select(r => Path.GetFileName(r.Path)));
    }

    [Fact]
    public void Leaves_out_captures_whose_files_are_gone()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("kept.png", Today));
        history.Add(Record("deleted.png", Today.AddMinutes(1)));
        File.Delete(Path.Combine(_folder, "deleted.png"));

        Assert.Equal(["kept.png"], history.TakenSince(Today).Select(r => Path.GetFileName(r.Path)));
    }

    [Fact]
    public void Survives_a_restart()
    {
        new CaptureHistory(HistoryPath).Add(Record("a.png", Today, seconds: 42));

        var record = Assert.Single(new CaptureHistory(HistoryPath).TakenSince(Today));

        Assert.Equal(CaptureKind.FullScreen, record.Kind);
        Assert.True(record.IsVideo);
        Assert.Equal(42, record.Seconds);
    }

    [Fact]
    public void The_same_file_is_listed_once()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("a.png", Today));
        history.Add(Record("a.png", Today.AddMinutes(1)));

        Assert.Single(history.TakenSince(Today));
    }

    [Fact]
    public void Old_captures_are_dropped()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("ancient.png", Today.AddDays(-40)));
        history.Add(Record("new.png", Today));

        Assert.DoesNotContain("ancient.png", File.ReadAllText(HistoryPath));
    }

    [Fact]
    public void The_latest_screenshot_skips_recordings()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("shot.png", Today));
        history.Add(Record("clip.mp4", Today.AddMinutes(1), seconds: 5));

        Assert.Equal("shot.png", Path.GetFileName(history.LatestScreenshot()?.Path));
    }

    [Fact]
    public void Images_opened_from_elsewhere_are_listed_but_arent_the_last_capture()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("shot.png", Today));
        history.Add(Record("photo.jpg", Today.AddMinutes(1)) with { Kind = CaptureKind.Opened });
        history.Close(Path.Combine(_folder, "photo.jpg"));

        Assert.Equal("shot.png", Path.GetFileName(history.LatestScreenshot()?.Path));
        Assert.True(history.Knows(Path.Combine(_folder, "PHOTO.jpg"))); // closed, but still known
        Assert.False(history.Knows(Path.Combine(_folder, "other.png")));
    }

    [Fact]
    public void An_unreadable_file_starts_a_new_history()
    {
        File.WriteAllText(HistoryPath, "{ not json");
        var history = new CaptureHistory(HistoryPath);

        Assert.Empty(history.TakenSince(Today));
        history.Add(Record("a.png", Today));
        Assert.Single(history.TakenSince(Today));
    }

    [Fact]
    public void A_closed_capture_leaves_the_list_until_reopened()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("a.png", Today));
        history.Add(Record("b.png", Today.AddMinutes(1)));
        var raised = 0;
        history.Changed += () => raised++;

        history.Close(Path.Combine(_folder, "B.PNG"));
        Assert.Equal(["a.png"], new CaptureHistory(HistoryPath).TakenSince(Today).Select(r => Path.GetFileName(r.Path)));
        Assert.True(File.Exists(Path.Combine(_folder, "b.png")));

        history.Reopen(Path.Combine(_folder, "b.png"));
        Assert.Equal(2, history.TakenSince(Today).Count);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void Recent_goes_back_as_many_days_as_set()
    {
        var history = new CaptureHistory(HistoryPath);
        history.Add(Record("today.png", Today));
        history.Add(Record("yesterday.png", Today.AddDays(-1)));
        history.Add(Record("last-week.png", Today.AddDays(-6)));
        history.Add(Record("older.png", Today.AddDays(-7)));
        var raised = 0;
        history.Changed += () => raised++;

        Assert.Equal(["today.png"], history.Recent().Select(r => Path.GetFileName(r.Path)));
        Assert.False(history.IsRecent(Path.Combine(_folder, "yesterday.png")));

        history.RecentDays = 7;

        Assert.Equal(["today.png", "yesterday.png", "last-week.png"], history.Recent().Select(r => Path.GetFileName(r.Path)));
        Assert.True(history.IsRecent(Path.Combine(_folder, "YESTERDAY.PNG")));
        Assert.False(history.IsRecent(Path.Combine(_folder, "older.png")));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Recent_days_stay_within_what_the_history_keeps()
    {
        var history = new CaptureHistory(HistoryPath) { RecentDays = 0 };
        Assert.Equal(1, history.RecentDays);

        history.RecentDays = 365;
        Assert.Equal(CaptureHistory.MaxRecentDays, history.RecentDays);
    }

    [Fact]
    public void Adding_raises_changed()
    {
        var history = new CaptureHistory(HistoryPath);
        var raised = 0;
        history.Changed += () => raised++;

        history.Add(Record("a.png", Today));

        Assert.Equal(1, raised);
    }

    /// <summary>A capture whose file exists, so it's listed.</summary>
    private CaptureRecord Record(string name, DateTime takenAt, double? seconds = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "");
        return new CaptureRecord(path, CaptureKind.FullScreen, takenAt, 1280, 720, seconds);
    }
}
