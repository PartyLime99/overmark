using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using Overmark.Editor;
using Overmark.Hotkeys;
using Overmark.Pinning;
using Overmark.Platform;
using Overmark.Recording;
using Overmark.Settings;
using Overmark.Tray;

namespace Overmark.Capture;

/// <summary>Turns hotkeys and toolbar buttons into captures, and hands each finished capture to the clipboard and disk.</summary>
internal sealed class CaptureController(
    Func<AppSettings> settings,
    Action<ScreenRect> rememberRegion,
    Action<bool> rememberFromCentre,
    Action<string> openEditor,
    Action openSettings,
    PinBoard pins,
    RecordingController recordings,
    CaptureHistory history,
    TrayIcon tray) : IDisposable
{
    // One overlay window per monitor, kept between captures (creating them is the slow part of opening the overlay).
    private readonly List<OverlayWindow> _pool = [];
    private readonly List<OverlayWindow> _active = [];
    private CaptureSession? _session;
    private CapturePopup? _popup;

    // Set while the editor's Take screenshot button is waiting for the capture.
    private Action<string?>? _editorWaiting;

    /// <summary>The file the most recent capture was saved to, if any.</summary>
    public string? LastSavedPath { get; private set; }

    public void Run(HotkeyAction action)
    {
        if (_session is { } session)
        {
            // Hotkeys pressed while the overlay is open act on it.
            switch (action)
            {
                case HotkeyAction.LastRegion:
                    session.CaptureLastRegion();
                    break;
                case HotkeyAction.FullScreen:
                    session.CaptureFullScreen();
                    break;
                case HotkeyAction.Record:
                    session.SetRecordMode(!session.RecordMode);
                    break;
            }

            return;
        }

        // The record hotkey stops a recording that's running.
        if (action == HotkeyAction.Record && recordings.IsRecording)
        {
            _ = recordings.StopAsync(keep: true);
            return;
        }

        try
        {
            switch (action)
            {
                case HotkeyAction.RegionCapture:
                    OpenOverlay();
                    break;
                case HotkeyAction.LastRegion:
                    CaptureLastRegionNow();
                    break;
                case HotkeyAction.FullScreen:
                    CaptureFullScreenNow();
                    break;
                case HotkeyAction.Record:
                    OpenOverlay(record: true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"{action.DisplayName()} failed", ex);
            CloseOverlay();
            tray.Notify("Capture failed", ex.Message);
            TakeEditorWaiting()?.Invoke(null);
        }
    }

    /// <summary>
    /// A region capture for the editor's Take screenshot button. <paramref name="done"/> gets the file it was saved to
    /// instead of the preview popping up, or null if it was cancelled or couldn't be saved. It isn't called if a
    /// recording is started instead, so that the editor stays out of the video.
    /// </summary>
    public void RunForEditor(Action<string?> done)
    {
        _editorWaiting = done;

        // If a hotkey got in first, the overlay is already open and its capture goes to the editor.
        if (_session is null)
        {
            Run(HotkeyAction.RegionCapture);
        }
    }

    /// <summary>Creates the overlay windows ahead of the first capture.</summary>
    public void Prepare()
    {
        foreach (var window in WindowsFor(Displays.GetMonitors()))
        {
            window.Prepare();
        }
    }

    public void Dispose()
    {
        foreach (var window in _pool)
        {
            window.Close();
        }

        _pool.Clear();
    }

    private void OpenOverlay(bool record = false)
    {
        var timer = Stopwatch.StartNew();
        var monitors = Displays.GetMonitors();
        var desktop = Displays.VirtualScreen(monitors);
        var screenshot = ScreenCapture.Capture(desktop);
        var copyMs = timer.ElapsedMilliseconds;
        var windows = WindowFinder.FindWindows(desktop);
        var cursor = Pointer.Position;
        var current = settings();

        var session = new CaptureSession(
            desktop, monitors, windows, current.LastRegion?.ToScreenRect(), current.AdjustBeforeCapture, cursor, Pointer.MoveTo,
            current.ShowCrosshair, current.ShowMagnifier, record, current.DrawFromCentre);
        session.Finished += outcome =>
        {
            // Corner or Centre picked on the toolbar sticks for next time.
            if (session.FromCentre != settings().DrawFromCentre)
            {
                rememberFromCentre(session.FromCentre);
            }

            OnSessionFinished(screenshot, outcome);
        };
        _session = session;

        // The toolbar goes on the monitor the pointer is on.
        var toolbarMonitor = monitors.FirstOrDefault(m => m.Bounds.Contains(cursor)) ?? monitors[0];
        OverlayWindow? toolbarWindow = null;
        foreach (var window in WindowsFor(monitors))
        {
            var hasToolbar = window.Monitor == toolbarMonitor;
            window.Begin(session, screenshot.Crop(window.Monitor.Bounds), hasToolbar);
            _active.Add(window);
            if (hasToolbar)
            {
                toolbarWindow = window;
            }
        }

        var shownMs = timer.ElapsedMilliseconds;
        var focused = ForegroundWindow.Activate(toolbarWindow!);
        toolbarWindow!.Focus();

        void LogTiming()
        {
            toolbarWindow.Revealed -= LogTiming;
            Log.Info($"Overlay visible after {timer.ElapsedMilliseconds} ms (screen copy {copyMs} ms, windows shown at {shownMs} ms; " +
                     $"{windows.Count} windows to snap to; keyboard focus {(focused ? "taken" : "NOT taken")})");
        }

        toolbarWindow.Revealed += LogTiming;
    }

    /// <summary>The pooled windows for <paramref name="monitors"/>, creating or dropping windows when the monitor layout has changed.</summary>
    private List<OverlayWindow> WindowsFor(IReadOnlyList<MonitorInfo> monitors)
    {
        foreach (var stale in _pool.Where(w => !monitors.Contains(w.Monitor)).ToList())
        {
            stale.Close();
            _pool.Remove(stale);
        }

        foreach (var monitor in monitors.Where(m => _pool.All(w => w.Monitor != m)))
        {
            var window = new OverlayWindow(monitor);
            window.SettingsRequested += () =>
            {
                _session?.Cancel();
                openSettings();
            };
            _pool.Add(window);
        }

        return [.. monitors.Select(m => _pool.First(w => w.Monitor == m))];
    }

    private void OnSessionFinished(Screenshot screenshot, CaptureOutcome? outcome)
    {
        CloseOverlay();
        var editor = TakeEditorWaiting();
        if (outcome is null)
        {
            Log.Info("Capture cancelled");
            editor?.Invoke(null);
            return;
        }

        if (outcome.Kind is CaptureKind.Region or CaptureKind.Window)
        {
            rememberRegion(outcome.Region);
        }

        if (outcome.Record)
        {
            recordings.Start(outcome.Region);
            return;
        }

        _ = DeliverAsync(screenshot.Crop(outcome.Region), outcome, editor);
    }

    private Action<string?>? TakeEditorWaiting()
    {
        var waiting = _editorWaiting;
        _editorWaiting = null;
        return waiting;
    }

    private void CloseOverlay()
    {
        _session = null;
        foreach (var window in _active)
        {
            window.End();
        }

        _active.Clear();
    }

    private void CaptureLastRegionNow()
    {
        var desktop = Displays.VirtualScreen(Displays.GetMonitors());
        if (settings().LastRegion?.ToScreenRect().Intersect(desktop) is not { } region)
        {
            // Nothing to repeat yet, so let the user pick a region.
            OpenOverlay();
            return;
        }

        _ = DeliverAsync(ScreenCapture.Capture(region).Image, new CaptureOutcome(region, CaptureKind.LastRegion));
    }

    private void CaptureFullScreenNow()
    {
        var monitors = Displays.GetMonitors();
        var cursor = Pointer.Position;
        var monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(cursor)) ?? monitors[0];
        _ = DeliverAsync(ScreenCapture.Capture(monitor.Bounds).Image, new CaptureOutcome(monitor.Bounds, CaptureKind.FullScreen));
    }

    private async Task DeliverAsync(BitmapSource image, CaptureOutcome outcome, Action<string?>? editor = null)
    {
        try
        {
            var current = settings();
            var folder = FileNamer.FolderFor(current);
            var result = await CaptureOutput.DeliverAsync(image, folder, current.FileNamePattern);

            var size = $"{outcome.Region.Width} × {outcome.Region.Height}";
            Log.Info($"Captured {outcome.Kind} {outcome.Region}: copied {result.Copied}, saved to {result.SavedPath ?? "(not saved)"}" +
                     (result.Problem is null ? "" : $"; {result.Problem}"));

            if (result.SavedPath is { } saved)
            {
                LastSavedPath = saved;
                history.Add(new CaptureRecord(saved, outcome.Kind, DateTime.Now, outcome.Region.Width, outcome.Region.Height));
            }

            if (editor is not null)
            {
                var tellEditor = editor;
                editor = null;
                tellEditor(result.SavedPath);
                if (result is { Copied: true, SavedPath: not null })
                {
                    return;
                }

                // Something went wrong, so the preview or notification below says what.
            }

            if (current.PopupSeconds > 0 && (result.Copied || result.SavedPath is not null))
            {
                ShowPopup(image, outcome, result, TimeSpan.FromSeconds(current.PopupSeconds));
                return;
            }

            switch (result)
            {
                case { Copied: true, SavedPath: { } path }:
                    tray.Notify("Screenshot copied", $"{size}, saved as {Path.GetFileName(path)}. Click to edit.", () => openEditor(path));
                    break;
                case { SavedPath: { } path }:
                    tray.Notify("Screenshot saved", $"{size}, saved as {Path.GetFileName(path)}. {result.Problem} Click to edit.", () => openEditor(path));
                    break;
                case { Copied: true }:
                    tray.Notify("Screenshot copied, not saved", $"{size}. Couldn't save to {folder}: {result.Problem}");
                    break;
                default:
                    tray.Notify("Capture failed", result.Problem ?? "Unknown problem");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Couldn't deliver capture", ex);
            tray.Notify("Capture failed", ex.Message);
            editor?.Invoke(null);
        }
    }

    /// <summary>Shows the capture in the corner of the screen the user is on, replacing any earlier preview.</summary>
    private void ShowPopup(BitmapSource image, CaptureOutcome outcome, DeliveryResult result, TimeSpan showFor)
    {
        _popup?.Close();

        var heading = result switch
        {
            { Copied: true, SavedPath: not null } => "Copied and saved",
            { SavedPath: not null } => "Saved, not copied",
            _ => "Copied, not saved",
        };
        var path = result.SavedPath;
        var details = $"{outcome.Region.Width} × {outcome.Region.Height}" + (path is null ? "" : $"  ·  {Path.GetFileName(path)}");
        if (result.Problem is { } problem)
        {
            details += Environment.NewLine + problem;
        }

        Action? edit = path is null ? null : () => openEditor(path);

        // Copying the capture again (without its background) moves the clipboard on, so delete looks for the new copy.
        var clipboardVersion = result.ClipboardVersion;
        Action? delete = path is null ? null : () => Delete(path, clipboardVersion);
        var monitors = Displays.GetMonitors();
        var pointer = Pointer.Position;
        var monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(pointer)) ?? monitors[0];
        var pinAt = new PixelPoint(outcome.Region.Left, outcome.Region.Top);

        var popup = new CapturePopup(image, heading, details, path, monitor, showFor, edit, () => pins.Open(image, pinAt, edit), delete,
            removeWhite: () =>
            {
                if (Transparency.RemoveWhite(image, new Int32Rect(0, 0, image.PixelWidth, image.PixelHeight)) is not { } cleared)
                {
                    return (null, "No white background touching the edges");
                }

                if (!CaptureOutput.TryCopy(cleared, out var problem))
                {
                    Log.Warn(problem ?? "Couldn't copy the capture without its background");
                    return (null, "Couldn't copy it, the clipboard is busy");
                }

                clipboardVersion = NativeMethods.GetClipboardSequenceNumber();
                Log.Info("Copied the capture without its white background");
                return (cleared, "Background removed and copied");
            });
        popup.Closed += (_, _) =>
        {
            if (_popup == popup)
            {
                _popup = null;
            }
        };
        _popup = popup;
        popup.Show();
    }

    /// <summary>The preview's delete button: a capture made by mistake goes to the Recycle Bin and off the clipboard.</summary>
    private void Delete(string path, uint? clipboardVersion)
    {
        if (CaptureOutput.TryDiscard(path, clipboardVersion, out var problem))
        {
            Log.Info($"Deleted {path}");
            return;
        }

        Log.Warn($"Couldn't delete {path}: {problem}");
        tray.Notify("Couldn't delete the screenshot", $"{Path.GetFileName(path)}: {problem}");
    }
}
