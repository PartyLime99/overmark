using Overmark.Hotkeys;
using Overmark.Platform;

namespace Overmark.Settings;

/// <summary>Everything stored in settings.json.</summary>
internal sealed class AppSettings
{
    public HotkeySettings Hotkeys { get; set; } = new();

    /// <summary>Where screenshots are saved. Empty means Pictures\Screenshots.</summary>
    public string? SaveFolder { get; set; } = "";

    /// <summary>Where screen recordings are saved. Empty means the same folder as screenshots.</summary>
    public string? RecordingFolder { get; set; } = "";

    /// <summary>File names as a .NET date/time format, without the .png extension.</summary>
    public string? FileNamePattern { get; set; } = "yyyy-MM-dd_HH-mm-ss";

    /// <summary>
    /// False (default): capture as soon as the mouse button is released.
    /// True: after selecting, adjust the selection and press Enter (or double-click) to capture.
    /// </summary>
    public bool AdjustBeforeCapture { get; set; }

    /// <summary>Whether the capture overlay shows the full-screen crosshair lines.</summary>
    public bool ShowCrosshair { get; set; } = true;

    /// <summary>Whether the capture overlay shows the magnifier beside the pointer.</summary>
    public bool ShowMagnifier { get; set; } = true;

    /// <summary>
    /// False (default): a dragged selection goes from corner to corner.
    /// True: the press is the selection's centre and the drag pulls out a corner, growing it evenly both ways.
    /// </summary>
    public bool DrawFromCentre { get; set; }

    /// <summary>How many seconds the preview popup stays up after a capture. 0 shows a plain notification instead.</summary>
    public double PopupSeconds { get; set; } = 5;

    /// <summary>Frames a second for screen recordings: 15, 30 or 60.</summary>
    public int RecordFrameRate { get; set; } = 30;

    /// <summary>Whether recordings show the mouse pointer.</summary>
    public bool RecordCursor { get; set; } = true;

    /// <summary>How many days the editor's list of recent captures goes back: 1 (just today), 3, 7, 14 or 30.</summary>
    public int RecentDays { get; set; } = 1;

    /// <summary>Whether an installed Overmark checks GitHub for new versions and installs them on the next restart.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The most recent region or window capture, repeated by Last region.</summary>
    public SavedRegion? LastRegion { get; set; }

    /// <summary>The editor's last-used tool, colour and thickness.</summary>
    public EditorSettings Editor { get; set; } = new();

    /// <summary>True once the user has answered the prompt about Windows' own Print Screen setting.</summary>
    public bool SnippingKeyPromptDismissed { get; set; }
}

/// <summary>
/// Hotkeys as text, e.g. "Shift+PrintScreen". Several for one action are separated by commas, e.g.
/// "PrintScreen, Win+Shift+S". An empty value or "None" turns an action's hotkey off.
/// </summary>
internal sealed class HotkeySettings
{
    public string? RegionCapture { get; set; } = "PrintScreen";

    public string? LastRegion { get; set; } = "Shift+PrintScreen";

    public string? FullScreen { get; set; } = "Ctrl+PrintScreen";

    /// <summary>Starts a recording (pick the area as for a screenshot), or stops one.</summary>
    public string? Record { get; set; } = "Ctrl+Shift+PrintScreen";

    public string? Get(HotkeyAction action) => action switch
    {
        HotkeyAction.RegionCapture => RegionCapture,
        HotkeyAction.LastRegion => LastRegion,
        HotkeyAction.FullScreen => FullScreen,
        HotkeyAction.Record => Record,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    public void Set(HotkeyAction action, string? hotkey)
    {
        switch (action)
        {
            case HotkeyAction.RegionCapture:
                RegionCapture = hotkey;
                break;
            case HotkeyAction.LastRegion:
                LastRegion = hotkey;
                break;
            case HotkeyAction.FullScreen:
                FullScreen = hotkey;
                break;
            case HotkeyAction.Record:
                Record = hotkey;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }
}

/// <summary>The editor's choices, remembered between captures.</summary>
internal sealed class EditorSettings
{
    /// <summary>Freehand, Line, Arrow, Curve, Rectangle, Ellipse, Triangle, RightTriangle, Highlighter, Redact (a solid box), Pixelate, Text, Dimension or Angle.</summary>
    public string? Tool { get; set; } = "Arrow";

    /// <summary>A colour like "#E53935".</summary>
    public string? Colour { get; set; } = "#E53935";

    /// <summary>Line thickness in image pixels, from 1 to 30.</summary>
    public double StrokeWidth { get; set; } = 5;

    public bool CurveArrowhead { get; set; }

    /// <summary>Whether text goes on a box of a contrasting colour.</summary>
    public bool TextBoxed { get; set; }

    /// <summary>The colour last picked with the custom colour button, if any.</summary>
    public string? CustomColour { get; set; }

    /// <summary>What rectangles, circles and triangles are filled with, a colour like "#1E88E5", or null for no fill.</summary>
    public string? FillColour { get; set; }

    /// <summary>Whether the list of recent captures is shown down the editor's left side.</summary>
    public bool ShowRecentCaptures { get; set; } = true;
}

/// <summary>A desktop rectangle in physical pixels.</summary>
internal sealed class SavedRegion
{
    public int Left { get; set; }

    public int Top { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public static SavedRegion From(ScreenRect rect) => new() { Left = rect.Left, Top = rect.Top, Width = rect.Width, Height = rect.Height };

    public ScreenRect ToScreenRect() => new(Left, Top, Width, Height);
}
