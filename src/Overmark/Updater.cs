using System.Windows.Threading;
using Overmark.Settings;
using Velopack;
using Velopack.Sources;

namespace Overmark;

/// <summary>What the updater is doing, for the settings window.</summary>
internal enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    Ready,
    Failed,
    NotInstalled,
}

/// <summary>
/// Checks GitHub Releases for a newer Overmark now and then, and downloads it quietly. Velopack installs it the
/// next time Overmark starts, or straight away when asked from Settings. Only an installed copy updates; a
/// development build does nothing.
/// </summary>
internal sealed class Updater
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    private readonly Func<AppSettings> _settings;
    private readonly Action<string, string> _notify;
    private readonly DispatcherTimer _timer;
    private UpdateManager? _manager;
    private VelopackAsset? _downloaded;

    /// <param name="notify">Shows a notification: title, then text.</param>
    public Updater(Func<AppSettings> settings, Action<string, string> notify, Dispatcher dispatcher)
    {
        _settings = settings;
        _notify = notify;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = FirstCheck };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckEvery;
            if (_settings().CheckForUpdates)
            {
                await CheckAsync(manual: false);
            }
        };
        _timer.Start();
    }

    /// <summary>Raised on the UI thread whenever <see cref="State"/> changes.</summary>
    public event Action? StateChanged;

    public UpdateState State { get; private set; } = UpdateState.Idle;

    /// <summary>The version that's downloaded and ready to install, if any.</summary>
    public string? ReadyVersion => _downloaded?.Version.ToString();

    /// <summary>Checks now, whatever the setting, and downloads a newer version if there is one.</summary>
    public Task CheckNowAsync() => CheckAsync(manual: true);

    /// <summary>
    /// Has Velopack install the downloaded version and start Overmark again once this process exits. The caller
    /// then quits Overmark.
    /// </summary>
    public void InstallOnExit()
    {
        if (_manager is null || _downloaded is null)
        {
            return;
        }

        Log.Info($"Installing Overmark {ReadyVersion} and restarting");
        _manager.WaitExitThenApplyUpdates(_downloaded, silent: false, restart: true);
    }

    private async Task CheckAsync(bool manual)
    {
        if (_downloaded is not null || State == UpdateState.Checking)
        {
            return;
        }

        SetState(UpdateState.Checking);
        try
        {
            _manager ??= new UpdateManager(new GithubSource(AppInfo.RepositoryUrl, null, false));
            if (!_manager.IsInstalled)
            {
                SetState(UpdateState.NotInstalled);
                return;
            }

            var update = await _manager.CheckForUpdatesAsync();
            if (update is null)
            {
                SetState(UpdateState.UpToDate);
                return;
            }

            await _manager.DownloadUpdatesAsync(update);
            _downloaded = update.TargetFullRelease;
            Log.Info($"Downloaded Overmark {ReadyVersion}; it installs next time Overmark starts");
            SetState(UpdateState.Ready);
            if (!manual)
            {
                _notify("Overmark update ready", $"Version {ReadyVersion} installs next time Overmark starts, or install it now from Settings.");
            }
        }
        catch (Exception ex)
        {
            // Offline, GitHub unreachable, or no releases yet: try again later.
            Log.Warn($"Update check failed: {ex.Message}");
            SetState(UpdateState.Failed);
        }
    }

    private void SetState(UpdateState state)
    {
        State = state;
        StateChanged?.Invoke();
    }
}
