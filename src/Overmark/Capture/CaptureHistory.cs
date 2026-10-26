using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overmark.Capture;

/// <summary>One saved screenshot or recording, as remembered for the editor's list of recent captures.</summary>
/// <param name="Seconds">How long a recording is; null for a screenshot.</param>
/// <param name="Closed">Taken off the list with its close button (it comes back if it's opened again).</param>
internal sealed record CaptureRecord(string Path, CaptureKind Kind, DateTime TakenAt, int Width, int Height, double? Seconds = null, bool Closed = false)
{
    [JsonIgnore]
    public bool IsVideo => Seconds is not null;
}

/// <summary>
/// The captures Overmark has saved recently, kept in history.json next to the settings so the list survives
/// restarts. Only what Overmark itself saved, or opened in the editor, is listed; files that have since been deleted
/// or moved are left out when it's read. Used on the UI thread only.
/// </summary>
internal sealed class CaptureHistory(string filePath)
{
    /// <summary>Plenty for a busy month; older entries are dropped as new ones come in.</summary>
    private const int MaxRecords = 2000;

    /// <summary>The longest the list can be set to show (a month), and a day to spare.</summary>
    public const int MaxRecentDays = 30;

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(MaxRecentDays + 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private List<CaptureRecord>? _records;
    private int _recentDays = 1;

    /// <summary>Raised after a capture is added, or the list is set to show more or fewer days.</summary>
    public event Action? Changed;

    public string FilePath { get; } = filePath;

    /// <summary>How many days the list of recent captures goes back: 1 is just today, 7 is today and the 6 days before.</summary>
    public int RecentDays
    {
        get => _recentDays;
        set
        {
            var days = Math.Clamp(value, 1, MaxRecentDays);
            if (days != _recentDays)
            {
                _recentDays = days;
                Changed?.Invoke();
            }
        }
    }

    /// <summary>The start of the first day the list of recent captures shows.</summary>
    private DateTime RecentSince => DateTime.Today.AddDays(1 - RecentDays);

    public void Add(CaptureRecord record)
    {
        var records = Records();
        records.RemoveAll(r => string.Equals(r.Path, record.Path, StringComparison.OrdinalIgnoreCase));
        records.Add(record);

        var cutoff = record.TakenAt - KeepFor;
        records.RemoveAll(r => r.TakenAt < cutoff);
        if (records.Count > MaxRecords)
        {
            records.RemoveRange(0, records.Count - MaxRecords);
        }

        Write(records);
        Changed?.Invoke();
    }

    /// <summary>The recent captures (see <see cref="RecentDays"/>) whose files are still there and that haven't been closed, newest first.</summary>
    public IReadOnlyList<CaptureRecord> Recent() => TakenSince(RecentSince);

    /// <summary>The captures taken on <paramref name="day"/> or after whose files are still there and that haven't been closed, newest first.</summary>
    public IReadOnlyList<CaptureRecord> TakenSince(DateTime day) =>
        Records()
            .Where(r => r.TakenAt >= day.Date && !r.Closed && File.Exists(r.Path))
            .OrderByDescending(r => r.TakenAt)
            .ToList();

    /// <summary>True if <paramref name="path"/> was taken (or opened) recently enough to be on the list of recent captures.</summary>
    public bool IsRecent(string path) =>
        Records().Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase) && r.TakenAt >= RecentSince);

    /// <summary>Takes a capture off the list (the file stays where it is).</summary>
    public void Close(string path) => SetClosed(path, closed: true);

    /// <summary>Puts a closed capture back on the list, when it's opened again.</summary>
    public void Reopen(string path) => SetClosed(path, closed: false);

    private void SetClosed(string path, bool closed)
    {
        var records = Records();
        var index = records.FindIndex(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || records[index].Closed == closed)
        {
            return;
        }

        records[index] = records[index] with { Closed = closed };
        Write(records);
        Changed?.Invoke();
    }

    /// <summary>True if <paramref name="path"/> is in the history (even if it's been closed, or its file has gone).</summary>
    public bool Knows(string path) => Records().Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The most recent screenshot (not a recording, or an image opened from elsewhere) whose file is still there.</summary>
    public CaptureRecord? LatestScreenshot() =>
        Records().Where(r => !r.IsVideo && r.Kind != CaptureKind.Opened && File.Exists(r.Path)).MaxBy(r => r.TakenAt);

    private List<CaptureRecord> Records() => _records ??= Read();

    private List<CaptureRecord> Read()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<List<CaptureRecord>>(File.ReadAllText(FilePath), JsonOptions)?
                    .Where(r => !string.IsNullOrEmpty(r.Path))
                    .ToList() ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only a convenience: start a fresh list rather than get in the way.
            Log.Warn($"Couldn't read {FilePath}, starting a new capture history: {ex.Message}");
        }

        return [];
    }

    private void Write(List<CaptureRecord> records)
    {
        try
        {
            // Write next to the file and swap it in, so it's never left half-written.
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".saving";
            File.WriteAllText(temporary, JsonSerializer.Serialize(records, JsonOptions));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't save the capture history to {FilePath}: {ex.Message}");
        }
    }
}
