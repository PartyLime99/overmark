using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Overmark.Capture;
using Overmark.Platform;
using Overmark.Recording;
using Overmark.Settings;

namespace Overmark.Editor;

/// <summary>
/// Draws on a capture with the colour and thickness chosen beforehand, then copies, saves, drags or pins it.
/// Coordinates on the drawing surface are image pixels; zoom is a scale on top of that.
/// </summary>
internal partial class EditorWindow : Window
{
    private const double MinZoom = 0.1;
    private const double MaxZoom = 8;

    private static readonly ToolKind[] LineTools = [ToolKind.Line, ToolKind.Arrow, ToolKind.Curve];
    private static readonly ToolKind[] ShapeTools = [ToolKind.Rectangle, ToolKind.Ellipse, ToolKind.Triangle, ToolKind.RightTriangle];
    private static readonly ToolKind[] RedactTools = [ToolKind.Redact, ToolKind.Pixelate];
    private static readonly ToolKind[] MeasureTools = [ToolKind.Dimension, ToolKind.Angle];

    /// <summary>The tool's name and a one-line reminder of how it works, for the pill above the picture.</summary>
    private static readonly Dictionary<ToolKind, (string Name, string Hint)> ToolHints = new()
    {
        [ToolKind.Move] = ("Move", "drag a mark to move it, or its handles to reshape it · Shift+ or Ctrl+click, or drag a box, for several · double-click text to change it · arrow keys nudge · Delete removes · Ctrl+C, Ctrl+V copy"),
        [ToolKind.Freehand] = ("Freehand", "drag to draw · a click makes a dot"),
        [ToolKind.Line] = ("Line", "drag from start to end · Shift snaps to 0°, 45° or 90°"),
        [ToolKind.Arrow] = ("Arrow", "drag from tail to tip · Shift snaps to 0°, 45° or 90°"),
        [ToolKind.Curve] = ("Curve", "drag a line, then bend it from the handle in the middle · Enter finishes"),
        [ToolKind.Rectangle] = ("Rectangle", "drag a box · Shift makes a square"),
        [ToolKind.Ellipse] = ("Circle", "drag · Shift makes a perfect circle"),
        [ToolKind.Triangle] = ("Triangle", "drag a box · the point goes on the side you start from · Shift makes the box square"),
        [ToolKind.RightTriangle] = ("Right triangle", "drag a box · the right angle goes below or above where you start · Shift makes the box square"),
        [ToolKind.Highlighter] = ("Highlighter", "four times as wide, see-through · Shift keeps it straight"),
        [ToolKind.Redact] = ("Solid box", "drag a box over what to hide, to cover it in the pen's colour · Shift makes a square"),
        [ToolKind.Pixelate] = ("Pixelate", "drag a box over what to hide, to blur it into blocks · thickness sets the block size · Shift makes a square"),
        [ToolKind.Text] = ("Text", "click and type · Shift+Enter for a new line · size is 4 × thickness"),
        [ToolKind.Dimension] = ("Dimension", "click two points, then move to pick H, V or aligned and click · type a length (50 mm) to set the scale"),
        [ToolKind.Angle] = ("Angle", "click the corner, then a point on each side · move to pick which angle and click · Shift snaps the sides"),
        [ToolKind.Eraser] = ("Eraser", "click or drag across marks to remove them"),
        [ToolKind.Crop] = ("Crop", "drag a box, then press Enter"),
        [ToolKind.Eyedropper] = ("Eye dropper", "click the picture to load the pen with that colour · then back to the tool you had"),
    };

    /// <summary>The loaded pen's sample stroke, in its 38 px tile.</summary>
    private static readonly Geometry Squiggle = Frozen("M6,27 C11,7 18,32 23.5,17 C26,10.5 28.5,10.5 31,9.5");

    /// <summary>The loaded pen's sample for the shape tools: the shape itself.</summary>
    private static readonly Dictionary<ToolKind, Geometry> PenSamples = new()
    {
        [ToolKind.Rectangle] = Frozen("M8,10 H30 V28 H8 Z"),
        [ToolKind.Ellipse] = Frozen("M7,19 A12,9 0 1 1 31,19 A12,9 0 1 1 7,19 Z"),
        [ToolKind.Triangle] = Frozen("M19,8 L31,29 H7 Z"),
        [ToolKind.RightTriangle] = Frozen("M8,8 V30 H30 Z"),
    };

    private static Geometry Frozen(string data) => (Geometry)Geometry.Parse(data).GetAsFrozen();

    /// <summary>Stands in for the picture while no capture is open; it isn't shown.</summary>
    private static readonly BitmapSource NoPicture = MakeNoPicture();

    // The capture being edited, or none (null) with a note in its place. All three change when another capture is
    // shown in this window.
    private string? _path;
    private EditorDocument _document;
    private readonly DrawingTools _tools = new();
    private MoveTool _move;
    private readonly Action<EditorSettings> _rememberSettings;
    private readonly Action<BitmapSource> _pin;
    private readonly Dictionary<ToolKind, RadioButton> _toolButtons;
    private readonly List<RadioButton> _swatches = [];
    private readonly RadioButton _customSwatch;
    private readonly List<RadioButton> _fillSwatches = [];
    private readonly RadioButton _customFillSwatch;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly HoverFlyouts _flyouts = new();

    // Pick a colour (Shift+I): the next click on the picture says which colour goes, rather than drawing.
    private bool _pickingColour;
    private bool _pickedOnPointerDown;
    private ToolKind _lastDrawingTool = ToolKind.Arrow;
    private ToolKind _lastLineTool = ToolKind.Arrow;
    private ToolKind _lastShapeTool = ToolKind.Rectangle;
    private ToolKind _lastRedactTool = ToolKind.Redact;
    private ToolKind _lastMeasureTool = ToolKind.Dimension;
    private ToolKind _toolBeforeDropper = ToolKind.Move;

    // The picture's colours for the eye dropper, made when it's first needed and dropped whenever the picture changes.
    private ColourSampler? _sampler;
    private bool _syncingTools;
    private Color? _customColour;
    private Color? _customFill;
    private double _zoom = 1;
    private bool _fitToWindow = true;
    private bool _applyingSettings;
    private bool _leaving;
    private Point? _erasingFrom;

    // What Ctrl+C copies: the marks picked or drawn last, while they're still on the capture, or (none) the picture,
    // once it's shown, its tile in the list is clicked or the move tool clicks an empty spot on it.
    private IReadOnlyList<Mark> _copyTarget = [];

    // The marks last pasted from the clipboard (as they were there), and how many times, so each paste lands a step further on.
    private string? _pasted;
    private int _pastes;

    // Recent captures down the left side, with thumbnails kept between refreshes of the list.
    private readonly CaptureHistory? _history;
    private readonly Action<string>? _switchTo;
    private readonly Action<string>? _closeCapture;
    private readonly Action<string>? _deleteCapture;
    private readonly Func<string>? _howToCapture;

    // Opening images from elsewhere: a file (picked with Open, dropped, or pasted), or a picture pasted or dropped.
    private readonly Action<string>? _openFile;
    private readonly Action<BitmapSource>? _openPicture;

    // Keeps the marks editable for a day after the editor closes; null leaves them flattened, as before.
    private readonly EditStore? _edits;
    private readonly Dictionary<string, (DateTime Written, BitmapSource Image)> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private int _recentVersion;

    /// <param name="history">The captures to list down the left side; null leaves the list out.</param>
    /// <param name="switchTo">Opens another capture in place of this one, when it's picked from the list.</param>
    /// <param name="edits">Where marks are kept editable between editors; null flattens them for good on save.</param>
    /// <param name="document">The capture with its marks still editable (from <paramref name="edits"/>); null starts from <paramref name="image"/>.</param>
    /// <param name="path">The capture to edit, or null to open with none (a note says how to take one).</param>
    /// <param name="closeCapture">Takes a capture off the list, when its x is clicked (asking about unsaved marks first).</param>
    /// <param name="deleteCapture">Deletes the capture being edited, once the bin button has asked; null leaves the button out.</param>
    /// <param name="howToCapture">What the note says when no capture is open.</param>
    /// <param name="openFile">Opens an image file from elsewhere in place of this capture; null leaves out opening, pasting and dropping images.</param>
    /// <param name="openPicture">Saves a pasted (or dropped) picture as a capture and opens it in place of this one.</param>
    /// <param name="takeScreenshot">Takes a screenshot to open in this window; null leaves the buttons out.</param>
    public EditorWindow(
        string? path, BitmapSource? image, EditorSettings settings, Action<EditorSettings> rememberSettings, Action<BitmapSource> pin,
        CaptureHistory? history = null, Action<string>? switchTo = null, EditStore? edits = null, EditorDocument? document = null,
        Action<string>? closeCapture = null, Action<string>? deleteCapture = null, Func<string>? howToCapture = null,
        Action? openSettings = null, Action<string>? openFile = null, Action<BitmapSource>? openPicture = null,
        Action? takeScreenshot = null)
    {
        InitializeComponent();
        _path = path;
        _rememberSettings = rememberSettings;
        _pin = pin;
        _history = history;
        _switchTo = switchTo;
        _closeCapture = closeCapture;
        _deleteCapture = deleteCapture;
        _howToCapture = howToCapture;
        _openFile = openFile;
        _openPicture = openPicture;
        _edits = edits;
        _document = document ?? new EditorDocument(image ?? NoPicture);
        _move = new MoveTool(_document);
        AttachDocument();

        _toolButtons = new()
        {
            [ToolKind.Move] = MoveButton,
            [ToolKind.Freehand] = FreehandTool,
            [ToolKind.Line] = LineTool,
            [ToolKind.Arrow] = ArrowTool,
            [ToolKind.Curve] = CurveTool,
            [ToolKind.Rectangle] = RectangleTool,
            [ToolKind.Ellipse] = EllipseTool,
            [ToolKind.Triangle] = TriangleTool,
            [ToolKind.RightTriangle] = RightTriangleTool,
            [ToolKind.Highlighter] = HighlighterTool,
            [ToolKind.Redact] = RedactTool,
            [ToolKind.Pixelate] = PixelateTool,
            [ToolKind.Text] = TextTool,
            [ToolKind.Dimension] = DimensionTool,
            [ToolKind.Angle] = AngleTool,
            [ToolKind.Eraser] = EraserTool,
            [ToolKind.Crop] = CropTool,
            [ToolKind.Eyedropper] = EyedropperTool,
        };
        foreach (var (tool, button) in _toolButtons)
        {
            button.Checked += (_, _) =>
            {
                if (!_syncingTools)
                {
                    SelectTool(tool);
                }
            };
        }

        SetUpFlyout(LinesGroup, LinesFlyout, LineTools, () => _lastLineTool);
        SetUpFlyout(ShapesGroup, ShapesFlyout, ShapeTools, () => _lastShapeTool);
        SetUpFlyout(RedactGroup, RedactFlyout, RedactTools, () => _lastRedactTool);
        SetUpFlyout(MeasureGroup, MeasureFlyout, MeasureTools, () => _lastMeasureTool);

        _customSwatch = BuildSwatches();
        _customFillSwatch = BuildFillSwatches();
        _flyouts.Add(FillButton, FillFlyout, below: true);
        FillButton.Click += (_, _) => _flyouts.Open(FillFlyout);
        CustomFillButton.Click += (_, _) => PickCustomFill();
        ThicknessSlider.ValueChanged += (_, e) => SetThickness(e.NewValue);
        ThicknessSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => _document.FinishChanging()), handledEventsToo: true);
        ThinnerButton.Click += (_, _) => StepThickness(-1);
        ThickerButton.Click += (_, _) => StepThickness(1);
        ArrowheadToggle.Checked += (_, _) => SetCurveArrowhead(true);
        ArrowheadToggle.Unchecked += (_, _) => SetCurveArrowhead(false);
        TextBoxToggle.Checked += (_, _) => SetTextBoxed(true);
        TextBoxToggle.Unchecked += (_, _) => SetTextBoxed(false);
        TypingBox.TextChanged += (_, _) => _tools.SetText(TypingBox.Text);
        CustomColourButton.Click += (_, _) => PickCustomColour();
        UndoButton.Click += (_, _) => Undo();
        RedoButton.Click += (_, _) => _document.Redo();
        PlaceAboveDock(RemoveWhiteButton, RemoveWhiteFlyout);
        RemoveWhiteButton.Click += (_, _) => _flyouts.Open(RemoveWhiteFlyout);
        RemoveBackgroundButton.Click += (_, _) => RemoveWhiteBackground();
        RemoveAllWhiteButton.Click += (_, _) => RemoveWhiteBackground(everywhere: true);
        RemoveColourButton.Click += (_, _) => StartPickingColour();

        // The flyouts stay up by themselves, so they're put away when the window goes behind another or moves.
        Deactivated += (_, _) => CloseFlyouts();
        LocationChanged += (_, _) => CloseFlyouts();
        FitButton.Click += (_, _) => FitToWindow();
        ActualSizeButton.Click += (_, _) => SetZoom(1, null);
        CopyButton.Click += (_, _) => CopyPicture();
        SaveButton.Click += (_, _) => Save();
        PinButton.Click += (_, _) => Pin();
        DeleteButton.Click += (_, _) => DeleteCapture();
        SettingsButton.Click += (_, _) => openSettings?.Invoke();
        SettingsButton.Visibility = openSettings is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in new[] { ScreenshotButton, NoCaptureScreenshotButton })
        {
            button.Click += (_, _) => takeScreenshot?.Invoke();
            button.Visibility = takeScreenshot is null ? Visibility.Collapsed : Visibility.Visible;
        }

        MinimiseButton.Click += (_, _) => SystemCommands.MinimizeWindow(this);
        MaximiseButton.Click += (_, _) =>
        {
            if (WindowState == WindowState.Maximized)
            {
                SystemCommands.RestoreWindow(this);
            }
            else
            {
                SystemCommands.MaximizeWindow(this);
            }
        };
        CloseButton.Click += (_, _) => Close();
        SourceInitialized += (_, _) => RoundCorners();
        StateChanged += (_, _) => FitMaximisedWindow();

        DrawingLayer.MouseLeftButtonDown += OnPointerDown;
        DrawingLayer.MouseMove += OnPointerMove;
        DrawingLayer.MouseLeftButtonUp += OnPointerUp;
        DrawingLayer.MouseLeave += (_, _) =>
        {
            DrawingLayer.EraserAt = null;
            Loupe.Hide();
            DrawingLayer.Dropper = null;
        };
        Scroller.PreviewMouseWheel += OnMouseWheel;
        PreviewKeyDown += OnKeyDown;
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key is Key.LeftShift or Key.RightShift)
            {
                _tools.ShiftChanged(false);
            }
        };

        // Lambdas rather than method groups, so they reach whichever capture is showing now.
        _tools.Committed += mark =>
        {
            SayIfScaleChanges(() => _document.Add(mark));
            _copyTarget = [mark];
        };
        _tools.CropApplied += area => _document.CropTo(area);
        _tools.Edited += (mark, changed) =>
        {
            SayIfScaleChanges(() => _document.Replace(mark, changed));
            _copyTarget = changed is null ? [] : [changed];
        };
        _tools.PreviewChanged += ShowTypingBox;
        _tools.PreviewChanged += () => CommittedLayer.Hidden = _tools.Editing;
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            StatusText.Text = "";
        };

        Loaded += (_, _) => FitToWindow();
        SizeChanged += (_, _) =>
        {
            // In a narrow window the file name needs the room more.
            ScreenshotLabel.Visibility = ActualWidth < 860 ? Visibility.Collapsed : Visibility.Visible;
            if (_fitToWindow)
            {
                FitToWindow();
            }
        };
        DpiChanged += (_, _) =>
        {
            if (_fitToWindow)
            {
                FitToWindow();
            }
            else
            {
                ApplyZoom();
            }
        };
        Closing += OnClosing;

        RecentToggle.Checked += (_, _) => ShowRecentPane(true);
        RecentToggle.Unchecked += (_, _) => ShowRecentPane(false);
        OpenFolderButton.Click += (_, _) => ShowInExplorer();
        OpenImageButton.Click += (_, _) => OpenImage();
        NoCaptureOpenButton.Click += (_, _) => OpenImage();
        if (openFile is null || openPicture is null)
        {
            OpenImageButton.Visibility = Visibility.Collapsed;
            NoCaptureOpenPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            AllowDrop = true;
            PreviewDragEnter += OnDragOver;
            PreviewDragOver += OnDragOver;
            PreviewDrop += OnDrop;
        }
        if (history is null)
        {
            RecentToggle.Visibility = Visibility.Collapsed;
            RecentPane.Visibility = Visibility.Collapsed;
        }
        else
        {
            history.Changed += ListRecentCaptures;
            Closed += (_, _) => history.Changed -= ListRecentCaptures;
            ListRecentCaptures();
        }

        ApplySettings(settings);
        ShowWhetherCaptureOpen();
        UpdateCommands();
        if (document is not null)
        {
            ShowStatus("Marks still editable");
        }

        // Last, so the toolbar is complete (swatches included) when it's measured.
        SizeToImage(image);
    }

    private static bool IsShiftDown => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    private double DeviceScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>
    /// Opens big enough to show the capture at actual size when it fits, up to most of the screen, and at least
    /// wide enough for the dock to sit on one row. With no capture, it opens at its usual size.
    /// </summary>
    private void SizeToImage(BitmapSource? image)
    {
        var monitor = Displays.GetMonitors().FirstOrDefault(m => m.Bounds.Contains(Pointer.Position));
        var scale = (monitor?.Dpi ?? 96) / 96.0;
        var workArea = SystemParameters.WorkArea;
        if (image is null)
        {
            Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width * 0.9));
            Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height * 0.85));
            return;
        }

        // Measured with unlimited width, the dock's wrap panel reports its one-row size (margins included).
        Dock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var padding = SurfaceFrame.Padding;
        var chrome = TitleBar.Height + Dock.DesiredSize.Height + padding.Top + padding.Bottom + 24; // plus the scroll area's slack

        var pane = RecentPane.Visibility == Visibility.Visible ? RecentPane.Width : 0;
        var width = Math.Max(image.PixelWidth / scale + padding.Left + padding.Right + 24, Dock.DesiredSize.Width + 8) + pane;
        Width = Math.Max(MinWidth, Math.Min(width, workArea.Width * 0.9));
        Height = Math.Max(MinHeight, Math.Min(image.PixelHeight / scale + chrome, workArea.Height * 0.85));
    }

    /// <summary>
    /// A dock button standing for several tools. Resting the mouse on it pops up a flyout with all of them; clicking it
    /// picks the one last used from the group (or, while one of them is picked, brings the flyout back).
    /// </summary>
    private void SetUpFlyout(ToggleButton group, Popup flyout, ToolKind[] members, Func<ToolKind> last)
    {
        PlaceAboveDock(group, flyout);
        group.Click += (_, _) =>
        {
            if (members.Contains(_tools.Tool))
            {
                _flyouts.Open(flyout);
            }
            else
            {
                _toolButtons[last()].IsChecked = true;
            }

            ShowToolButtons(); // the click toggled the button; put it back to match the tool
        };

        foreach (var tool in members)
        {
            _toolButtons[tool].Click += (_, _) => flyout.IsOpen = false;
        }
    }

    /// <summary>Pops the flyout up centred above its dock button, and when the mouse rests on the button.</summary>
    private void PlaceAboveDock(FrameworkElement button, Popup flyout) => _flyouts.Add(button, flyout);

    /// <summary>Marks the selected tool in the dock and flyouts, and shows each group's current (or last) tool.</summary>
    private void ShowToolButtons()
    {
        var tool = _tools.Tool;
        if (LineTools.Contains(tool))
        {
            _lastLineTool = tool;
        }
        else if (ShapeTools.Contains(tool))
        {
            _lastShapeTool = tool;
        }
        else if (RedactTools.Contains(tool))
        {
            _lastRedactTool = tool;
        }
        else if (MeasureTools.Contains(tool))
        {
            _lastMeasureTool = tool;
        }

        _syncingTools = true;
        try
        {
            // The flyouts' buttons aren't in the dock's group, so the others are unchecked here rather than by WPF.
            foreach (var (kind, button) in _toolButtons)
            {
                button.IsChecked = kind == tool;
            }

            LinesGroup.IsChecked = LineTools.Contains(tool);
            ShapesGroup.IsChecked = ShapeTools.Contains(tool);
            RedactGroup.IsChecked = RedactTools.Contains(tool);
            MeasureGroup.IsChecked = MeasureTools.Contains(tool);
        }
        finally
        {
            _syncingTools = false;
        }

        LinesIcon.Data = ToolIcon(_lastLineTool);
        ShapesIcon.Data = ToolIcon(_lastShapeTool);
        MeasureIcon.Data = ToolIcon(_lastMeasureTool);

        // The redact icons are more than one shape, so both are there and one shows.
        var pixelate = _lastRedactTool == ToolKind.Pixelate;
        RedactSolidIcon.Visibility = pixelate ? Visibility.Collapsed : Visibility.Visible;
        RedactPixelateIcon.Visibility = pixelate ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The icon of the tool's button, borrowed for its group's button in the dock.</summary>
    private Geometry ToolIcon(ToolKind tool) =>
        ((DockPanel)_toolButtons[tool].Content).Children.OfType<System.Windows.Shapes.Path>().First().Data;

    private void CloseFlyouts() => _flyouts.CloseAll();

    /// <summary>Windows 11 rounds the corners of normal windows; a window with its own title bar has to ask.</summary>
    private void RoundCorners()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var round = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }

    /// <summary>
    /// A maximised window reaches past the screen's edges by the width of its (invisible) frame, so the content is
    /// pulled in by that much to keep the title bar and dock on screen.
    /// </summary>
    private void FitMaximisedWindow()
    {
        // Segoe Fluent Icons: Restore when maximised, Maximize otherwise.
        MaximiseGlyph.Text = ((char)(WindowState == WindowState.Maximized ? 0xE923 : 0xE922)).ToString();
        MaximiseButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximise";
        if (WindowState != WindowState.Maximized)
        {
            Root.Margin = new Thickness(0);
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (!NativeMethods.GetWindowRect(handle, out var rect))
        {
            return;
        }

        var centre = new PixelPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        if (Displays.GetMonitors().FirstOrDefault(m => m.Bounds.Contains(centre)) is not { } monitor)
        {
            return;
        }

        var work = monitor.WorkArea;
        var scale = DeviceScale;
        Root.Margin = new Thickness(
            Math.Max(0, work.Left - rect.Left) / scale,
            Math.Max(0, work.Top - rect.Top) / scale,
            Math.Max(0, rect.Right - work.Right) / scale,
            Math.Max(0, rect.Bottom - work.Bottom) / scale);
    }

    private RadioButton BuildSwatches()
    {
        var template = (ControlTemplate)FindResource("SwatchTemplate");
        for (var i = 0; i < Palette.Colours.Count; i++)
        {
            var swatch = MakeSwatch(template, Palette.Colours[i], $"{Palette.ColourNames[i]} ({i + 1})");
            _swatches.Add(swatch);
            SwatchPanel.Children.Add(swatch);
        }

        var custom = MakeSwatch(template, Colors.Transparent, "Custom colour (9)");
        custom.Visibility = Visibility.Collapsed;
        SwatchPanel.Children.Add(custom);
        return custom;
    }

    private RadioButton MakeSwatch(ControlTemplate template, Color colour, string toolTip)
    {
        var swatch = new RadioButton
        {
            Template = template,
            GroupName = "Colours",
            Focusable = false,
            Margin = new Thickness(1, 0, 1, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(colour),
            ToolTip = toolTip,
        };
        swatch.Checked += (_, _) => SelectColour(SwatchColour(swatch));

        // Checked doesn't fire for the pen's own colour, but clicking it should still recolour a selected mark.
        swatch.Click += (_, _) => _move.Recolour(SwatchColour(swatch));
        return swatch;
    }

    private static Color SwatchColour(RadioButton swatch) => ((SolidColorBrush)swatch.Background).Color;

    /// <summary>A swatch picked by its number key, which (like a click) recolours a selected mark.</summary>
    private void PickSwatch(RadioButton swatch)
    {
        swatch.IsChecked = true;
        _move.Recolour(SwatchColour(swatch));
    }

    /// <summary>
    /// The fill flyout's swatches: no fill (already there), the palette's colours, and the custom fill once one has been
    /// picked. Like the pen's, picking one also fills the shapes selected with the move tool.
    /// </summary>
    private RadioButton BuildFillSwatches()
    {
        var template = (ControlTemplate)FindResource("SwatchTemplate");
        SetUpFillSwatch(NoFillSwatch);
        for (var i = 0; i < Palette.Colours.Count; i++)
        {
            var swatch = MakeFillSwatch(template, Palette.Colours[i], $"{Palette.ColourNames[i]} fill (Shift+{i + 1})");
            _fillSwatches.Add(swatch);
            FillSwatchPanel.Children.Add(swatch);
        }

        var custom = MakeFillSwatch(template, Colors.Transparent, "Custom fill (Shift+9)");
        custom.Visibility = Visibility.Collapsed;
        FillSwatchPanel.Children.Add(custom);
        return custom;
    }

    private RadioButton MakeFillSwatch(ControlTemplate template, Color colour, string toolTip)
    {
        var swatch = new RadioButton
        {
            Template = template,
            GroupName = "Fills",
            Focusable = false,
            Margin = new Thickness(1, 0, 1, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(colour),
            ToolTip = toolTip,
        };
        SetUpFillSwatch(swatch);
        return swatch;
    }

    private void SetUpFillSwatch(RadioButton swatch)
    {
        swatch.Checked += (_, _) => SelectFill(FillOf(swatch));

        // As for the pen's swatches, clicking the fill already picked still fills a selected shape with it.
        swatch.Click += (_, _) =>
        {
            _move.Refill(FillOf(swatch));
            FillFlyout.IsOpen = false;
        };
    }

    /// <summary>The colour a fill swatch stands for, or null for no fill.</summary>
    private Color? FillOf(RadioButton swatch) => swatch == NoFillSwatch ? null : SwatchColour(swatch);

    /// <summary>A fill picked by its key (Shift and a number), which (like a click) fills the selected shapes.</summary>
    private void PickFill(RadioButton swatch)
    {
        swatch.IsChecked = true;
        _move.Refill(FillOf(swatch));
    }

    /// <summary>Fills the next shapes with <paramref name="colour"/> (null for none), and the move tool's selected shapes, if any.</summary>
    private void SelectFill(Color? colour)
    {
        _tools.FillColour = colour;
        ShowFillChip();
        ShowPen();
        RememberChoices();
        _move.Refill(colour);
    }

    /// <summary>
    /// The Fill chip in the hint pill, saying what shapes are filled with: shown for the shape tools, and for the move
    /// tool (or the eye dropper, which keeps its selection) while a shape is selected, so its fill can be changed.
    /// </summary>
    private void ShowFillChip()
    {
        var tool = _tools.Tool;
        var shown = ShapeTools.Contains(tool) || tool is ToolKind.Move or ToolKind.Eyedropper && _move.SelectedMarks.Any(mark => mark is ShapeMark);
        FillButton.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown)
        {
            FillFlyout.IsOpen = false;
        }

        var fill = _tools.FillColour;
        FillChipNone.Visibility = fill is null ? Visibility.Visible : Visibility.Collapsed;
        FillChipSwatch.Fill = fill is { } colour ? new SolidColorBrush(colour) : null;
        FillChipText.Text = fill is { } named ? $"{ColourName(named)} fill" : "No fill";
    }

    /// <summary>A palette colour's name, or Custom.</summary>
    private static string ColourName(Color colour) => Palette.Colours.ToList().IndexOf(colour) is var index and >= 0 ? Palette.ColourNames[index] : "Custom";

    private void PickCustomFill()
    {
        var start = _tools.FillColour ?? _tools.Colour;
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(start.R, start.G, start.B),
        };
        FillFlyout.IsOpen = false;
        if (dialog.ShowDialog(new Win32Owner(this)) != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        SetCustomFill(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        _customFillSwatch.IsChecked = true;
        SelectFill(_customFill); // in case the custom fill was already picked
    }

    private void SetCustomFill(Color colour)
    {
        _customFill = colour;
        _customFillSwatch.Background = new SolidColorBrush(colour);
        _customFillSwatch.Visibility = Visibility.Visible;
    }

    private void SelectTool(ToolKind tool)
    {
        _pickingColour = false;
        Loupe.End();

        // The eye dropper hands back to whatever was in use before it, once it's picked a colour.
        if (tool == ToolKind.Eyedropper && _tools.Tool != ToolKind.Eyedropper)
        {
            _toolBeforeDropper = _tools.Tool;
        }

        _tools.Tool = tool;
        ArrowheadToggle.Visibility = tool == ToolKind.Curve ? Visibility.Visible : Visibility.Collapsed;
        TextBoxToggle.Visibility = tool == ToolKind.Text ? Visibility.Visible : Visibility.Collapsed;
        ShowScale();
        ToolNameText.Text = ToolHints[tool].Name;
        HintText.Text = ToolHints[tool].Hint;
        ShowToolButtons();
        ShowPen();
        ShowFillChip();

        // The eraser shows its own circle instead of the crosshair; the move tool's pointer shows what it would grab.
        DrawingLayer.Cursor = tool switch
        {
            ToolKind.Eraser => Cursors.None,
            ToolKind.Text => Cursors.IBeam,
            ToolKind.Move => Cursors.Arrow,
            _ => Cursors.Cross,
        };
        if (tool != ToolKind.Eraser)
        {
            DrawingLayer.EraserAt = null;
        }

        if (tool != ToolKind.Eyedropper)
        {
            DrawingLayer.Dropper = null;
        }

        // The eye dropper keeps the move tool's selection, so the colour it picks goes to the selected marks too.
        if (tool is not (ToolKind.Move or ToolKind.Eyedropper))
        {
            _move.ClearSelection();
        }

        // Moving, erasing, cropping and picking a colour are one-off jobs, so the next capture opens with the last drawing tool.
        if (tool is not (ToolKind.Move or ToolKind.Eraser or ToolKind.Crop or ToolKind.Eyedropper))
        {
            _lastDrawingTool = tool;
            RememberChoices();
        }
    }

    /// <summary>Loads the pen with <paramref name="colour"/>, and gives it to the move tool's selected mark, if any.</summary>
    private void SelectColour(Color colour)
    {
        _tools.Colour = colour;
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        Resources["PenBrush"] = brush;
        ShowPen();
        RememberChoices();
        _move.Recolour(colour);
    }

    /// <summary>The slider's thickness goes to the pen, and to the move tool's selected mark, if any.</summary>
    private void SetThickness(double thickness)
    {
        _tools.Width = thickness;
        ShowPen();
        RememberChoices();

        // Dragging the slider's thumb changes the selected mark as it goes, as one undo step when it's let go.
        _move.SetThickness(thickness, finished: !ThicknessSlider.IsMouseCaptureWithin);
    }

    /// <summary>
    /// The dots either side of the slider, and [ and ]: thinner or thicker by <paramref name="by"/>, stepping from the
    /// thickness of what's being changed (text being typed, or the selected marks, if they're all as thick) if there
    /// is one, else the pen's.
    /// </summary>
    private void StepThickness(double by)
    {
        IReadOnlyList<Mark> changing = _tools.Typing is not null ? (_tools.Preview is { } typed ? [typed] : []) : _move.SelectedMarks;
        var thicknesses = changing.Select(mark => Math.Round(mark.Thickness)).Distinct().ToList();
        var from = thicknesses.Count == 1 ? thicknesses[0] : ThicknessSlider.Value;
        var thickness = Math.Clamp(from + by, ThicknessSlider.Minimum, ThicknessSlider.Maximum);
        if (ThicknessSlider.Value == thickness)
        {
            // The pen is already there, but what's being changed isn't.
            SetThickness(thickness);
        }
        else
        {
            ThicknessSlider.Value = thickness;
        }
    }

    /// <summary>
    /// The loaded pen in the dock: a sample in the pen's colour and thickness (or "Aa" at the text size for the text
    /// tool, or a box for the redact tool), the colour's name, and the thickness, or for the text tool the text size it
    /// gives, and for pixelating the block size. For a shape tool, the sample is that shape, filled as it will be, and
    /// the fill is named after the thickness.
    /// </summary>
    private void ShowPen()
    {
        var colour = _tools.Colour;
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        var tool = _tools.Tool;
        var text = tool == ToolKind.Text;
        var redact = RedactTools.Contains(tool);
        var pixelate = tool == ToolKind.Pixelate;
        var shape = ShapeTools.Contains(tool);
        var fill = shape ? _tools.FillColour : null;

        PenSample.Visibility = text || redact ? Visibility.Collapsed : Visibility.Visible;
        PenSampleText.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        PenSampleBox.Visibility = redact ? Visibility.Visible : Visibility.Collapsed;
        PenSampleBox.Background = pixelate ? (Brush)FindResource("MosaicBrush") : brush;
        PenSample.Stroke = brush;
        PenSample.Data = PenSamples.GetValueOrDefault(tool, Squiggle);
        PenSample.Fill = fill is { } fillColour ? new SolidColorBrush(fillColour) : null;
        PenSample.StrokeLineJoin = shape ? PenLineJoin.Miter : PenLineJoin.Round;
        PenSampleText.Foreground = brush;
        PenSampleText.FontSize = Math.Min(Palette.StrokeWidth(ToolKind.Text, _tools.Width), 22);

        // Capped so the sample stays inside its tile; the number beside it is exact.
        var highlighter = tool == ToolKind.Highlighter;
        PenSample.StrokeThickness = highlighter ? Math.Min(Palette.StrokeWidth(tool, _tools.Width), 22) : Math.Min(_tools.Width, shape ? 6 : 14);
        PenSample.Opacity = highlighter ? Palette.HighlighterAlpha / 255.0 : 1;
        PenSample.StrokeStartLineCap = PenSample.StrokeEndLineCap = highlighter ? PenLineCap.Flat : PenLineCap.Round;

        var index = Palette.Colours.ToList().IndexOf(colour);
        PenColourText.Text = pixelate ? "Pixelate" : index >= 0 ? Palette.ColourNames[index] : "Custom";
        ThicknessText.Text = text ? $"{Palette.StrokeWidth(ToolKind.Text, _tools.Width):0} px text"
            : pixelate ? $"{Palette.BlockSize(_tools.Width)} px blocks"
            : redact ? "solid box"
            : fill is { } filled ? $"{_tools.Width:0} px, {ColourName(filled)} fill"
            : $"{_tools.Width:0} px";
    }

    private void SetCurveArrowhead(bool on)
    {
        _tools.CurveArrowhead = on;
        RememberChoices();
    }

    private void SetTextBoxed(bool on)
    {
        _tools.TextBoxed = on;
        RememberChoices();
    }

    /// <summary>
    /// Puts the text box over text being typed, so it takes the keyboard and shows the caret, lined up so its
    /// (invisible) letters sit exactly on the drawn ones. Hides it again when the text is finished or dropped.
    /// </summary>
    private void ShowTypingBox()
    {
        if (_tools.Typing is not { } typing)
        {
            if (TypingBox.Visibility == Visibility.Visible)
            {
                TypingBox.Visibility = Visibility.Collapsed;
                TypingBox.Clear();
                Focus();
            }

            return;
        }

        TypingBox.FontSize = typing.FontSize;
        TypingBox.CaretBrush = new SolidColorBrush(typing.Colour);
        if (TypingBox.Visibility != Visibility.Visible)
        {
            // A dimension starts with its measured length, selected so typing replaces it.
            TypingBox.Visibility = Visibility.Visible;
            TypingBox.Text = typing.Text;
            TypingBox.SelectAll();
            TypingBox.Focus();
        }

        TypingBox.UpdateLayout();

        // Where the box draws its first letter, which isn't quite its top-left corner.
        var first = TypingBox.GetRectFromCharacterIndex(0);
        var inset = first.IsEmpty ? new Vector() : (Vector)first.TopLeft;
        var left = typing.Origin.X - inset.X;
        var top = typing.Origin.Y - inset.Y;
        Canvas.SetLeft(TypingBox, left);
        Canvas.SetTop(TypingBox, top);

        // A dimension's text may have been turned: the box turns with it, about its centre, so the caret stays on the letters.
        var frame = typing.Frame;
        TypingBox.RenderTransform = typing.Angle == 0
            ? Transform.Identity
            : new RotateTransform(typing.Angle, frame.X + frame.Width / 2 - left, frame.Y + frame.Height / 2 - top);
    }

    private void PickCustomColour()
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(_tools.Colour.R, _tools.Colour.G, _tools.Colour.B),
        };
        if (dialog.ShowDialog(new Win32Owner(this)) != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        SetCustomColour(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        _customSwatch.IsChecked = true;
        SelectColour(_customColour!.Value); // in case the custom swatch was already selected
    }

    private void SetCustomColour(Color colour)
    {
        _customColour = colour;
        _customSwatch.Background = new SolidColorBrush(colour);
        _customSwatch.Visibility = Visibility.Visible;
    }

    /// <summary>The colour of the picture as it's shown (marks and all) at <paramref name="point"/>, for the eye dropper.</summary>
    private Color? ColourAt(Point point)
    {
        _sampler ??= ColourSampler.Of(_document);
        return _sampler.At(point);
    }

    /// <summary>
    /// The eye dropper's click: loads the pen with the colour under it (its palette swatch if it's one of those, else
    /// as the custom colour), gives it to any marks selected with the move tool, and goes back to the tool from before.
    /// A see-through spot has no colour to pick, so the eye dropper stays for another try.
    /// </summary>
    private void PickColourAt(Point point)
    {
        if (ColourAt(point) is not { } colour)
        {
            ShowStatus("Nothing to pick there: it's see-through");
            return;
        }

        var index = Palette.Colours.ToList().IndexOf(colour);
        if (index >= 0)
        {
            PickSwatch(_swatches[index]);
        }
        else
        {
            SetCustomColour(colour);
            _customSwatch.IsChecked = true;
            SelectColour(colour); // in case the custom swatch was already selected
        }

        ShowStatus($"Picked {(index >= 0 ? Palette.ColourNames[index] : Hex(colour))}");
        _toolButtons[_toolBeforeDropper].IsChecked = true;
    }

    private void ApplySettings(EditorSettings settings)
    {
        _applyingSettings = true;
        try
        {
            if (ParseColour(settings.CustomColour) is { } custom)
            {
                SetCustomColour(custom);
            }

            var colour = ParseColour(settings.Colour) ?? Palette.Colours[0];
            var index = Palette.Colours.ToList().IndexOf(colour);
            if (index >= 0)
            {
                _swatches[index].IsChecked = true;
            }
            else
            {
                SetCustomColour(colour);
                _customSwatch.IsChecked = true;
            }

            var thickness = double.IsFinite(settings.StrokeWidth) && settings.StrokeWidth > 0 ? settings.StrokeWidth : Palette.DefaultThickness;
            ThicknessSlider.Value = Math.Clamp(thickness, Palette.MinimumThickness, Palette.MaximumThickness);
            SetThickness(ThicknessSlider.Value);
            ArrowheadToggle.IsChecked = settings.CurveArrowhead;
            _tools.CurveArrowhead = settings.CurveArrowhead;
            TextBoxToggle.IsChecked = settings.TextBoxed;
            _tools.TextBoxed = settings.TextBoxed;

            var fill = ParseColour(settings.FillColour);
            var fillIndex = fill is { } filled ? Palette.Colours.ToList().IndexOf(filled) : -1;
            if (fill is null)
            {
                NoFillSwatch.IsChecked = true;
            }
            else if (fillIndex >= 0)
            {
                _fillSwatches[fillIndex].IsChecked = true;
            }
            else
            {
                SetCustomFill(fill.Value);
                _customFillSwatch.IsChecked = true;
            }

            _tools.FillColour = fill;
            ShowRecent = settings.ShowRecentCaptures;

            var tool = Enum.TryParse<ToolKind>(settings.Tool, true, out var saved) && saved is not (ToolKind.Move or ToolKind.Eraser or ToolKind.Crop or ToolKind.Eyedropper)
                ? saved
                : ToolKind.Arrow;
            _toolButtons[tool].IsChecked = true;
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private void RememberChoices()
    {
        if (_applyingSettings)
        {
            return;
        }

        _rememberSettings(new EditorSettings
        {
            Tool = _lastDrawingTool.ToString(),
            Colour = Hex(_tools.Colour),
            StrokeWidth = _tools.Width,
            CurveArrowhead = _tools.CurveArrowhead,
            TextBoxed = _tools.TextBoxed,
            CustomColour = _customColour is { } custom ? Hex(custom) : null,
            FillColour = _tools.FillColour is { } fill ? Hex(fill) : null,
            ShowRecentCaptures = RecentToggle.IsChecked == true,
        });
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        DrawingLayer.CaptureMouse();
        var point = e.GetPosition(DrawingLayer);
        if (_pickingColour)
        {
            _pickedOnPointerDown = true;
            RemoveColourAt(point, everywhere: IsShiftDown);
            e.Handled = true;
            return;
        }

        switch (_tools.Tool)
        {
            case ToolKind.Eraser:
                _erasingFrom = point;
                _document.EraseAt(point, DrawingLayer.EraserRadius);
                break;
            case ToolKind.Eyedropper:
                PickColourAt(point);
                break;
            case ToolKind.Move:
                // A click away from text whose words are being changed finishes it; double-clicking text starts changing them.
                _tools.Finish();
                if (e.ClickCount == 2 && _move.TextAt(point) is { } text)
                {
                    _move.ClearSelection();
                    _tools.EditText(text);
                }
                else
                {
                    // Shift or Ctrl adds to the selection. Clicking a mark picks it for Ctrl+C; clicking an empty
                    // spot picks the picture.
                    _move.PointerDown(point, IsShiftDown || Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                    _copyTarget = [.. _move.SelectedMarks];
                }

                break;
            default:
                _tools.PointerDown(point, IsShiftDown, DrawingLayer.HandleRadius * 1.5);
                break;
        }

        e.Handled = true;
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (_pickingColour)
        {
            ShowLoupe(e.GetPosition(DrawingLayer));
            return;
        }

        var point = e.GetPosition(DrawingLayer);
        if (_tools.Tool == ToolKind.Move)
        {
            if (DrawingLayer.IsMouseCaptured)
            {
                _move.PointerMove(point, IsShiftDown);
            }
            else
            {
                DrawingLayer.Cursor = _move.GripAt(point) switch
                {
                    MoveGrip.TextAngle => Cursors.Hand,
                    MoveGrip.Handle => _move.HandleAt(point) switch
                    {
                        ShapeHandle.TopLeft or ShapeHandle.BottomRight => Cursors.SizeNWSE,
                        ShapeHandle.TopRight or ShapeHandle.BottomLeft => Cursors.SizeNESW,
                        ShapeHandle.Top or ShapeHandle.Bottom => Cursors.SizeNS,
                        ShapeHandle.Left or ShapeHandle.Right => Cursors.SizeWE,
                        _ => Cursors.Cross,
                    },
                    null => Cursors.Arrow,
                    _ => Cursors.SizeAll,
                };
            }

            return;
        }

        if (_tools.Tool == ToolKind.Eyedropper)
        {
            DrawingLayer.Dropper = (point, ColourAt(point));
            return;
        }

        if (_tools.Tool != ToolKind.Eraser)
        {
            _tools.PointerMove(point, IsShiftDown);
            return;
        }

        DrawingLayer.EraserAt = point;
        if (_erasingFrom is { } from)
        {
            // Erase along the whole path, so a fast drag doesn't skip over thin marks.
            var radius = DrawingLayer.EraserRadius;
            var steps = Math.Max(1, (int)Math.Ceiling((point - from).Length / (radius / 2)));
            for (var i = 1; i <= steps; i++)
            {
                _document.EraseAt(from + (point - from) * i / steps, radius);
            }

            _erasingFrom = point;
        }
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (_pickedOnPointerDown)
        {
            _pickedOnPointerDown = false; // the click picked a colour; there's nothing to finish
        }
        else if (_erasingFrom is not null)
        {
            _erasingFrom = null;
            _document.FinishErasing();
        }
        else if (_tools.Tool == ToolKind.Move)
        {
            _move.PointerUp();
        }
        else
        {
            _tools.PointerUp(e.GetPosition(DrawingLayer), IsShiftDown);
        }

        DrawingLayer.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var step = IsShiftDown ? 5 : 1;
        e.Handled = true;

        // Opening or pasting an image works with or without a capture open (while typing, Ctrl+V pastes text); a copied
        // mark pastes onto the capture that's open.
        if (ctrl && key == Key.O && _openFile is not null)
        {
            OpenImage();
            return;
        }

        if (ctrl && key == Key.V && _tools.Typing is null && (_path is not null || _openFile is not null))
        {
            Paste();
            return;
        }

        if (_path is null)
        {
            // No capture open: nothing to draw on, copy or save.
            e.Handled = false;
            return;
        }

        if (_tools.Typing is not null)
        {
            // While typing, keys go to the text box (Ctrl+C copies text, Ctrl+Z undoes typing, and so on), apart from these.
            switch (key)
            {
                case Key.Enter when !IsShiftDown:
                    _tools.Finish();
                    break;
                case Key.Escape:
                    Escape();
                    break;
                case Key.Tab:
                    // Would move the keyboard away from the text box, with nowhere useful to go.
                    break;
                case Key.S when ctrl:
                    Save();
                    break;
                case Key.D0 or Key.NumPad0 when ctrl:
                    FitToWindow();
                    break;
                case Key.D1 or Key.NumPad1 when ctrl:
                    SetZoom(1, null);
                    break;
                default:
                    e.Handled = false;
                    break;
            }

            return;
        }

        if (_move.Selection.Count > 0 && !ctrl)
        {
            // The move tool's selection: arrow keys nudge it, Delete removes it, Esc lets go of it.
            var nudge = IsShiftDown ? 10 : 1;
            Vector? offset = key switch
            {
                Key.Left => new Vector(-nudge, 0),
                Key.Right => new Vector(nudge, 0),
                Key.Up => new Vector(0, -nudge),
                Key.Down => new Vector(0, nudge),
                _ => null,
            };
            if (offset is { } by)
            {
                _move.Nudge(by);
                return;
            }

            if (key is Key.Delete or Key.Back)
            {
                _move.DeleteSelected();
                return;
            }

            if (key == Key.Escape)
            {
                // Letting go of the marks leaves Ctrl+C copying the picture.
                _move.ClearSelection();
                _copyTarget = [];
                return;
            }
        }

        switch (key)
        {
            case Key.LeftShift or Key.RightShift:
                _tools.ShiftChanged(true);
                e.Handled = false;
                break;
            case Key.Z when ctrl && IsShiftDown:
            case Key.Y when ctrl:
                _document.Redo();
                break;
            case Key.Z when ctrl:
                Undo();
                break;
            case Key.C when ctrl:
                Copy();
                break;
            case Key.A when ctrl:
                SelectAll();
                break;
            case Key.S when ctrl:
                Save();
                break;
            case Key.D0 or Key.NumPad0 when ctrl:
                FitToWindow();
                break;
            case Key.D1 or Key.NumPad1 when ctrl:
                SetZoom(1, null);
                break;
            case Key.OemPlus or Key.Add when ctrl:
                SetZoom(_zoom * 1.25, null);
                break;
            case Key.OemMinus or Key.Subtract when ctrl:
                SetZoom(_zoom / 1.25, null);
                break;
            case Key.Enter:
                _tools.Finish();
                break;
            case Key.Escape when _flyouts.AnyOpen:
                CloseFlyouts();
                break;
            case Key.Escape when _pickingColour:
                StopPickingColour();
                break;
            case Key.Escape:
                Escape();
                break;
            case Key.OemOpenBrackets:
                StepThickness(-step);
                break;
            case Key.OemCloseBrackets:
                StepThickness(step);
                break;
            case Key.P when !ctrl:
                FreehandTool.IsChecked = true;
                break;
            case Key.L when !ctrl:
                LineTool.IsChecked = true;
                break;
            case Key.A when !ctrl:
                ArrowTool.IsChecked = true;
                break;
            case Key.C when !ctrl:
                CurveTool.IsChecked = true;
                break;
            case Key.R when !ctrl:
                RectangleTool.IsChecked = true;
                break;
            case Key.O when !ctrl:
                EllipseTool.IsChecked = true;
                break;
            case Key.G when !ctrl && IsShiftDown:
                RightTriangleTool.IsChecked = true;
                break;
            case Key.G when !ctrl:
                TriangleTool.IsChecked = true;
                break;
            case Key.H when !ctrl:
                HighlighterTool.IsChecked = true;
                break;
            case Key.M when !ctrl && IsShiftDown:
                PixelateTool.IsChecked = true;
                break;
            case Key.M when !ctrl:
                RedactTool.IsChecked = true;
                break;
            case Key.T when !ctrl:
                TextTool.IsChecked = true;
                break;
            case Key.D when !ctrl && IsShiftDown:
                AngleTool.IsChecked = true;
                break;
            case Key.D when !ctrl:
                DimensionTool.IsChecked = true;
                break;
            case Key.V when !ctrl:
                MoveButton.IsChecked = true;
                break;
            case Key.E when !ctrl:
                EraserTool.IsChecked = true;
                break;
            case Key.X when !ctrl:
                CropTool.IsChecked = true;
                break;
            case Key.I when !ctrl && IsShiftDown:
                StartPickingColour();
                break;
            case Key.I when !ctrl:
                EyedropperTool.IsChecked = true;
                break;
            case Key.B when !ctrl && IsShiftDown:
                RemoveWhiteBackground(everywhere: true);
                break;
            case Key.B when !ctrl:
                RemoveWhiteBackground();
                break;
            case Key.D0 when !ctrl && IsShiftDown:
                PickFill(NoFillSwatch);
                break;
            case >= Key.D1 and <= Key.D8 when !ctrl && IsShiftDown:
                PickFill(_fillSwatches[key - Key.D1]);
                break;
            case Key.D9 when !ctrl && IsShiftDown:
                if (_customFill is not null)
                {
                    PickFill(_customFillSwatch);
                }

                break;
            case >= Key.D1 and <= Key.D8 when !ctrl:
                PickSwatch(_swatches[key - Key.D1]);
                break;
            case >= Key.NumPad1 and <= Key.NumPad8 when !ctrl:
                PickSwatch(_swatches[key - Key.NumPad1]);
                break;
            case Key.D9 or Key.NumPad9 when !ctrl && _customColour is not null:
                PickSwatch(_customSwatch);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    /// <summary>
    /// Makes a change to the marks, and if it set the scale dimensions measure in (a length was typed into one) or took
    /// it away, says so.
    /// </summary>
    private void SayIfScaleChanges(Action change)
    {
        var before = _document.Scale;
        change();
        var after = _document.Scale;
        if (after is not null && after != before)
        {
            ShowStatus($"Scale set: {after.Describe()}");
        }
        else if (after is null && before is not null)
        {
            ShowStatus("Dimensions measure in pixels again");
        }
    }

    /// <summary>The scale dimensions measure in, for the dimension tool and in its pill; nothing while it's pixels.</summary>
    private void ShowScale()
    {
        var scale = _path is null ? null : _document.Scale;
        _tools.Scale = scale;
        ScaleText.Text = scale?.Describe() ?? "";
        ScaleChip.Visibility = scale is not null && _tools.Tool == ToolKind.Dimension ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Esc: drops anything part-done (a mark being drawn, a crop box, text being typed, a dimension being placed) and
    /// goes back to the move tool. Text whose words were being changed is left as it was.
    /// </summary>
    private void Escape()
    {
        // Dropped first: switching tools would keep text being typed or a curve being bent.
        _tools.Cancel();
        MoveButton.IsChecked = true;
    }

    /// <summary>Undo drops a part-drawn mark or crop box first, then works back through finished edits.</summary>
    private void Undo()
    {
        if (_tools.HasPending)
        {
            _tools.Cancel();
        }
        else
        {
            _document.Undo();
        }
    }

    private void UpdateCommands()
    {
        UndoButton.IsEnabled = _document.CanUndo;
        RedoButton.IsEnabled = _document.CanRedo;
        var name = _path is null ? null : Path.GetFileName(_path);
        Title = name is null ? "Overmark" : $"{(_document.HasUnsavedChanges ? "*" : "")}{name} - Overmark";
        FileNameText.Text = name ?? "Overmark";
        UnsavedPill.Visibility = _document.HasUnsavedChanges ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows only the cropped part: the surface is the crop's size, with the full image shifted inside it.</summary>
    private void ShowCrop()
    {
        var crop = _document.Crop;
        if (Surface.Width == crop.Width && Surface.Height == crop.Height && Layers.Margin.Left == -crop.X && Layers.Margin.Top == -crop.Y)
        {
            return;
        }

        Surface.Width = crop.Width;
        Surface.Height = crop.Height;
        Layers.Margin = new Thickness(-crop.X, -crop.Y, 0, 0);
        if (_fitToWindow && IsLoaded)
        {
            FitToWindow();
        }
    }

    /// <summary>Shows the picture as it is now, over a checkerboard where it's see-through.</summary>
    private void ShowPicture()
    {
        Picture.Source = _document.Image;
        DrawingLayer.Picture = _document.Image;
        Checkerboard.Visibility = _document.IsSeeThrough ? Visibility.Visible : Visibility.Collapsed;
        Surface.Background = _document.IsSeeThrough ? Brushes.Transparent : Brushes.White;
    }

    /// <summary>B: the white background goes; Shift+B (<paramref name="everywhere"/>): all pure white goes.</summary>
    private void RemoveWhiteBackground(bool everywhere = false)
    {
        RemoveWhiteFlyout.IsOpen = false; // picked from it, or by key while it was open
        _tools.Finish();
        var removed = _document.RemoveWhiteBackground(everywhere);
        ShowStatus((removed, everywhere) switch
        {
            (true, false) => "White background removed (Ctrl+Z brings it back)",
            (true, true) => "All white removed (Ctrl+Z brings it back)",
            (false, false) => "No white background touching the edges",
            (false, true) => "No pure white to remove",
        });
    }

    /// <summary>Pick a colour (Shift+I): the next click on the picture removes the colour under it (see <see cref="RemoveColourAt"/>).</summary>
    private void StartPickingColour()
    {
        CloseFlyouts();
        _tools.Finish();
        _pickingColour = true;
        DrawingLayer.Cursor = Cursors.Cross;
        DrawingLayer.EraserAt = null;
        ToolNameText.Text = "Remove a colour";
        HintText.Text = "click it on the picture; hold Shift to take it everywhere. Esc cancels";
        Loupe.Begin(_document.Image, (_document.Crop.X, _document.Crop.Y));
        if (DrawingLayer.IsMouseOver)
        {
            ShowLoupe(Mouse.GetPosition(DrawingLayer));
        }
    }

    /// <summary>Back to the tool that was picked, as it was.</summary>
    private void StopPickingColour() => SelectTool(_tools.Tool);

    /// <summary>The magnifier over the picture's pixel at <paramref name="point"/> (on the drawing layer), or none off the picture.</summary>
    private void ShowLoupe(Point point)
    {
        var x = (int)Math.Floor(point.X);
        var y = (int)Math.Floor(point.Y);
        var crop = _document.Crop;
        if (x < crop.X || y < crop.Y || x >= crop.X + crop.Width || y >= crop.Y + crop.Height)
        {
            Loupe.Hide();
            return;
        }

        Loupe.Show(DrawingLayer.TranslatePoint(point, Loupe), (x, y));
    }

    /// <summary>
    /// Makes the colour of the picture at <paramref name="point"/> (marks aside) see-through: the patch of it joined to
    /// that spot, or with <paramref name="everywhere"/> all of it.
    /// </summary>
    private void RemoveColourAt(Point point, bool everywhere)
    {
        StopPickingColour();
        var x = (int)Math.Floor(point.X);
        var y = (int)Math.Floor(point.Y);
        var crop = _document.Crop;
        if (x < crop.X || y < crop.Y || x >= crop.X + crop.Width || y >= crop.Y + crop.Height)
        {
            return;
        }

        var bgra = new byte[4];
        new FormatConvertedBitmap(_document.Image, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), bgra, 4, 0);
        if (bgra[3] != 255)
        {
            ShowStatus(bgra[3] == 0 ? "That spot is already see-through" : "That spot is part see-through already; pick a solid colour");
            return;
        }

        var colour = Color.FromRgb(bgra[2], bgra[1], bgra[0]);
        var removed = _document.RemoveColour(colour, everywhere, (x, y));
        ShowStatus(removed
            ? $"{(everywhere ? "All of" : "Removed")} #{colour.R:X2}{colour.G:X2}{colour.B:X2}{(everywhere ? " removed" : "")} (Ctrl+Z brings it back)"
            : "Nothing to remove there");
    }

    /// <summary>The marks Ctrl+C copies (see <see cref="_copyTarget"/>) that are still on the capture; none for the picture.</summary>
    private IReadOnlyList<Mark> MarksToCopy => [.. _copyTarget.Where(mark => _document.Marks.Any(m => ReferenceEquals(m, mark)))];

    /// <summary>Ctrl+C: copies the marks picked or drawn last (see <see cref="MarksToCopy"/>), or else the picture.</summary>
    private void Copy()
    {
        _tools.Finish();
        var marks = MarksToCopy;
        if (marks.Count == 0)
        {
            CopyPicture();
            return;
        }

        // A dimension saying what it measures (or the one whose typed length set the scale) measures again where it's pasted.
        var copied = marks.Select(mark => new CopiedMark(mark, mark is DimensionMark dimension && (dimension.SetsScale || _document.ShowsMeasurement(dimension)))).ToList();
        if (MarkClipboard.TryCopy(copied, out var problem))
        {
            _pasted = null;
            ShowStatus(marks.Count == 1 ? $"{MarkClipboard.NameOf(marks[0])} copied (Ctrl+V pastes it)" : $"{marks.Count} marks copied (Ctrl+V pastes them)");
        }
        else
        {
            ShowStatus(problem!);
        }
    }

    /// <summary>The Copy button, and Ctrl+C with no marks picked: copies the picture, crop and marks included.</summary>
    private void CopyPicture()
    {
        _tools.Finish();
        ShowStatus(CaptureOutput.TryCopy(_document.Render(), out var problem) ? "Picture copied to the clipboard" : problem!);
    }

    /// <summary>Pins the image and gets the editor out of the way; edits stay in the minimised editor.</summary>
    private void Pin()
    {
        _tools.Finish();
        _pin(_document.Render());
        WindowState = WindowState.Minimized;
    }

    /// <summary>Saves over the capture file. Returns false if that failed.</summary>
    private bool Save()
    {
        _tools.Finish();
        if (_path is not { } path)
        {
            return false;
        }

        try
        {
            // Write next to the file and swap it in, so a failed save never leaves a half-written capture. An image
            // opened from elsewhere keeps its format (a JPEG stays a JPEG).
            var temporary = path + ".saving";
            File.WriteAllBytes(temporary, ImageFiles.Encode(_document.Render(), path));
            File.Move(temporary, path, overwrite: true);
            _document.MarkSaved();
            ShowStatus("Saved");
            KeepEditable(path);

            // Its thumbnail in the list now shows the marks.
            _thumbnails.Remove(path);
            ListRecentCaptures();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't save {path}", ex);
            MessageBox.Show(this, $"Couldn't save {Path.GetFileName(path)}:\n\n{ex.Message}", "Overmark", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>Ctrl+O, or the open buttons: picks an image file to mark up, which opens in place of this capture.</summary>
    private void OpenImage()
    {
        if (_openFile is null)
        {
            return;
        }

        _tools.Finish();
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Open an image to mark up", Filter = ImageFiles.DialogFilter };
        if (dialog.ShowDialog(this) == true)
        {
            _openFile(dialog.FileName);
        }
    }

    /// <summary>
    /// Ctrl+V: marks copied from a capture are pasted onto this one. A picture on the clipboard is saved as a new
    /// capture and opens in place of this one; an image file copied in File Explorer opens as it is.
    /// </summary>
    private void Paste()
    {
        if (_path is not null && MarkClipboard.Read() is { } text && MarkClipboard.FromText(text) is { } copied)
        {
            PasteMarks(text, copied);
            return;
        }

        var (file, picture) = ImageFiles.FromClipboard();
        if (file is not null)
        {
            _openFile?.Invoke(file);
        }
        else if (picture is not null)
        {
            _openPicture?.Invoke(picture);
        }
        else
        {
            ShowStatus(_path is null ? "Nothing to paste: copy a picture, or an image file, first" : "Nothing to paste: copy a mark, a picture or an image file first");
        }
    }

    /// <summary>
    /// Pastes copied marks (<paramref name="text"/> as they were on the clipboard) onto this capture, selected with the
    /// move tool so they can be dragged into place. Pasting the same ones again lands each copy a step further on.
    /// </summary>
    private void PasteMarks(string text, IReadOnlyList<CopiedMark> copied)
    {
        _tools.Finish();
        _pastes = text == _pasted ? _pastes + 1 : 1;
        _pasted = text;
        MoveButton.IsChecked = true;
        _move.Paste(copied, _pastes);
    }

    /// <summary>Ctrl+A: the move tool, with every mark selected.</summary>
    private void SelectAll()
    {
        _tools.Finish();
        MoveButton.IsChecked = true;
        _move.SelectAll();
    }

    /// <summary>An image file, or a picture, dragged over the editor can be dropped on it to open.</summary>
    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (ImageFiles.HasImage(e.Data))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // Files, but not images: not here (text dragged into text being typed is left to the text box).
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!ImageFiles.HasImage(e.Data))
        {
            return;
        }

        e.Handled = true;
        var (file, picture) = ImageFiles.Read(e.Data);

        // Opening it may ask questions, which shouldn't hold up the app the image was dragged from.
        Dispatcher.InvokeAsync(() =>
        {
            Activate();
            if (file is not null)
            {
                _openFile?.Invoke(file);
            }
            else if (picture is not null)
            {
                _openPicture?.Invoke(picture);
            }
        });
    }

    /// <summary>
    /// Throws the capture away, after asking: the file goes to the Recycle Bin (so it can be put back), unsaved changes
    /// and all, and the editor moves on to the next capture (see <see cref="EditorLauncher.DeleteCapture"/>).
    /// </summary>
    private void DeleteCapture()
    {
        if (_path is not { } path || _deleteCapture is not { } delete)
        {
            return;
        }

        var answer = MessageBox.Show(
            this, $"Delete {Path.GetFileName(path)}?\n\nIt goes to the Recycle Bin, so you can put it back from there.", "Overmark",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
        {
            delete(path);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_leaving && !ConfirmLeave())
        {
            e.Cancel = true;
        }
    }

    /// <summary>
    /// Before closing or switching to another capture: asks whether to save unsaved changes (saving them if so).
    /// Returns false if the user cancelled, or the save failed, so the capture should stay open.
    /// </summary>
    public bool ConfirmLeave()
    {
        _tools.Finish();
        if (_path is not { } path || !_document.HasUnsavedChanges)
        {
            return true;
        }

        var answer = MessageBox.Show(
            this, $"Save your changes to {Path.GetFileName(path)}?", "Overmark", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.No)
        {
            // Not saving means the unsaved marks go, including any kept from switching away earlier.
            _edits?.DiscardDraft(path);
            return true;
        }

        return answer == MessageBoxResult.Yes && Save();
    }

    /// <summary>
    /// Before switching to another capture: unsaved marks are kept as a draft for a day, rather than asking about
    /// saving, so they're still there (and still unsaved) when the capture is opened again.
    /// </summary>
    public void KeepDraft()
    {
        _tools.Finish();
        if (_path is not null && _document.HasUnsavedChanges)
        {
            _edits?.KeepDraft(_path, _document);
        }
    }

    /// <summary>Closes without asking about unsaved changes (they've been asked about, or kept as a draft).</summary>
    public void CloseWithoutAsking()
    {
        _leaving = true;
        Close();
    }

    /// <summary>
    /// After a save, which flattened the marks into the file: keeps them editable for a day, or forgets the editable
    /// copy if there's nothing on the capture left to edit.
    /// </summary>
    private void KeepEditable(string path)
    {
        if (_edits is null)
        {
            return;
        }

        var crop = _document.Crop;
        var image = _document.Image;
        if (_document.Marks.Count == 0 && crop.X == 0 && crop.Y == 0 && crop.Width == image.PixelWidth && crop.Height == image.PixelHeight)
        {
            _edits.Forget(path);
        }
        else
        {
            _edits.KeepSaved(path, _document);
        }
    }

    /// <summary>Whether the list of recent captures is showing (it never shows without a history to list).</summary>
    public bool ShowRecent
    {
        get => RecentToggle.IsChecked == true;
        set => RecentToggle.IsChecked = value && _history is not null;
    }

    private void ShowRecentPane(bool show)
    {
        RecentPane.Visibility = show && _history is not null ? Visibility.Visible : Visibility.Collapsed;
        RememberChoices();

        // The picture's area changed size, so fit it again once the layout has caught up.
        if (_fitToWindow && IsLoaded)
        {
            Dispatcher.InvokeAsync(FitToWindow, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// Fills the list with the recent captures, newest first, the open one marked. Thumbnails are read in the
    /// background (small, so it's quick) and kept, so refreshing the list after a new capture only reads the new one.
    /// </summary>
    private void ListRecentCaptures()
    {
        if (_history is null)
        {
            return;
        }

        var records = _history.Recent();
        RecentCount.Text = records.Count == 1 ? "1 capture" : $"{records.Count} captures";
        RecentList.Children.Clear();
        if (records.Count == 0)
        {
            RecentList.Children.Add(new TextBlock
            {
                Text = _history.RecentDays == 1 ? "Captures you take today show up here." : $"Captures from the last {_history.RecentDays} days show up here.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x6D)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 4, 6, 0),
            });
            return;
        }

        var toLoad = new List<(string Path, Image Target)>();
        foreach (var record in records)
        {
            var (item, thumbnail) = MakeRecentItem(record);
            RecentList.Children.Add(item);
            if (thumbnail is null)
            {
                continue;
            }

            var written = File.GetLastWriteTimeUtc(record.Path);
            if (_thumbnails.TryGetValue(record.Path, out var known) && known.Written == written)
            {
                thumbnail.Source = known.Image;
            }
            else
            {
                toLoad.Add((record.Path, thumbnail));
            }
        }

        if (toLoad.Count > 0)
        {
            var version = ++_recentVersion;
            _ = Task.Run(() =>
            {
                foreach (var (file, target) in toLoad)
                {
                    var written = File.GetLastWriteTimeUtc(file);
                    if (LoadThumbnail(file) is not { } loaded)
                    {
                        continue;
                    }

                    Dispatcher.InvokeAsync(() =>
                    {
                        _thumbnails[file] = (written, loaded);
                        if (version == _recentVersion)
                        {
                            target.Source = loaded;
                        }
                    });
                }
            });
        }
    }

    /// <summary>One capture in the list: its thumbnail (or a play tile for a video), what kind it is and when.</summary>
    private (Button Item, Image? Thumbnail) MakeRecentItem(CaptureRecord record)
    {
        const double tileWidth = 144;
        const double tileHeight = 81;
        var tile = new Grid
        {
            Width = tileWidth,
            Height = tileHeight,
            Clip = new RectangleGeometry(new Rect(0, 0, tileWidth, tileHeight), 6, 6),
            Background = new SolidColorBrush(record.IsVideo ? Color.FromRgb(0x2B, 0x30, 0x38) : Color.FromRgb(0xEE, 0xF0, 0xF3)),
        };

        Image? thumbnail = null;
        if (record.IsVideo)
        {
            tile.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M0,0 L12,7 L0,14 Z"),
                Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var length = TimeSpan.FromSeconds(record.Seconds ?? 0);
            tile.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x16, 0x19, 0x1D)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 5, 5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock
                {
                    Text = $"{(int)length.TotalMinutes}:{length.Seconds:00}",
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 10,
                    Foreground = Brushes.White,
                },
            });
        }
        else
        {
            thumbnail = new Image { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
            RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.HighQuality);
            tile.Children.Add(thumbnail);

            // Unsaved marks left behind by switching away (the thumbnail is the saved file, without them).
            if (!string.Equals(record.Path, _path, StringComparison.OrdinalIgnoreCase) && _edits?.HasDraft(record.Path) == true)
            {
                tile.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xCC)),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(5, 5, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    ToolTip = "Has unsaved marks, kept from when you switched away",
                    Child = new TextBlock
                    {
                        Text = "Unsaved",
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x7A, 0x4E, 0x00)),
                    },
                });
            }
        }

        var caption = new DockPanel { Margin = new Thickness(2, 5, 2, 1) };
        var time = new TextBlock
        {
            Text = WhenTaken(record.TakenAt),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x6D)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Right); // "Dock" alone is the dock along the bottom
        caption.Children.Add(time);
        caption.Children.Add(new TextBlock { Text = KindName(record), FontSize = 12, FontWeight = FontWeights.SemiBold });

        var content = new StackPanel();
        content.Children.Add(tile);
        content.Children.Add(caption);

        var open = string.Equals(record.Path, _path, StringComparison.OrdinalIgnoreCase);
        var item = new Button
        {
            Style = (Style)FindResource("RecentItem"),
            Content = content,
            Tag = open ? "open" : null,
            ToolTip = $"{Path.GetFileName(record.Path)}  ·  {record.Width} × {record.Height}  ·  {record.TakenAt.ToString("g", CultureInfo.CurrentCulture)}" + (record.IsVideo ? "  ·  click to play" : open ? "  ·  open now" : ""),
        };
        item.Click += (_, _) => OpenRecent(record);

        // An x in the corner takes it off the list: always there on the open capture, on the others while hovered.
        if (_closeCapture is { } closeCapture)
        {
            var close = new Button
            {
                Style = (Style)FindResource("TileClose"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 5, 5, 0),
                Visibility = open ? Visibility.Visible : Visibility.Hidden,
                ToolTip = open ? "Close this capture (asks first if it has unsaved changes)" : "Take it off the list (asks first if it has unsaved marks)",
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M1,1 L9,9 M9,1 L1,9"),
                    Stroke = Brushes.White,
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                },
            };
            close.Click += (_, e) =>
            {
                // Stop the click here: it would carry on to the tile it sits on, which opens the capture again.
                e.Handled = true;
                closeCapture(record.Path);
            };
            tile.Children.Add(close);
            if (!open)
            {
                item.MouseEnter += (_, _) => close.Visibility = Visibility.Visible;
                item.MouseLeave += (_, _) => close.Visibility = Visibility.Hidden;
            }
        }

        return (item, thumbnail);
    }

    /// <summary>The capture this window is editing, or null if none is open.</summary>
    public string? CapturePath => _path;

    /// <summary>
    /// Whether a dialog is open over this window (a question such as whether to save or delete, or the colour
    /// picker), which Windows shows by disabling the window until it's answered.
    /// </summary>
    public bool IsShowingDialog
    {
        get
        {
            var handle = new WindowInteropHelper(this).Handle;
            return handle != IntPtr.Zero && !NativeMethods.IsWindowEnabled(handle);
        }
    }

    /// <summary>
    /// Shows another capture in this window, in place of the current one, so switching doesn't flash a new window
    /// open and the old one closed. The current one's unsaved changes must already be dealt with (kept as a draft,
    /// saved or thrown away). <paramref name="document"/> brings back a capture whose marks are still editable.
    /// </summary>
    public void ShowCapture(string path, BitmapSource image, EditorDocument? document) =>
        Show(path, document ?? new EditorDocument(image), kept: document is not null);

    /// <summary>Shows no capture, with a note in the picture's place saying how to take one (as when the last one is deleted).</summary>
    public void ShowNoCapture() => Show(null, new EditorDocument(NoPicture), kept: false);

    private void Show(string? path, EditorDocument document, bool kept)
    {
        _tools.Cancel();
        _document.Changed -= OnDocumentChanged;
        _move.Changed -= FollowSelection;
        _path = path;
        _document = document;
        _move = new MoveTool(_document);
        _copyTarget = [];
        _leaving = false;
        _erasingFrom = null;
        DrawingLayer.EraserAt = null;
        DrawingLayer.Dropper = null;
        AttachDocument();

        ShowWhetherCaptureOpen();
        UpdateCommands();
        ListRecentCaptures();
        _fitToWindow = true;
        if (IsLoaded)
        {
            FitToWindow();
        }
        else
        {
            ApplyZoom();
        }

        _statusTimer.Stop();
        StatusText.Text = "";
        if (kept)
        {
            ShowStatus("Marks still editable");
        }
    }

    /// <summary>
    /// With a capture open, the picture and everything for drawing on it; without one, a note in the picture's place
    /// saying how to take one, and nothing to copy, save or delete.
    /// </summary>
    private void ShowWhetherCaptureOpen()
    {
        var open = _path is not null;
        var appearing = open && Scroller.Visibility != Visibility.Visible;
        foreach (var element in new UIElement[] { Scroller, ToolPill, ZoomPill, Dock, PinButton, CopyButton, SaveButton, OpenFolderButton })
        {
            element.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }

        DeleteButton.Visibility = open && _deleteCapture is not null ? Visibility.Visible : Visibility.Collapsed;
        NoCaptureNote.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        NoCaptureHint.Text = _howToCapture?.Invoke() ?? "Take a screenshot to start editing, and it opens here.";

        // The picture's area has only just appeared, so fit the picture to it once the layout has caught up.
        if (appearing && IsLoaded)
        {
            Dispatcher.InvokeAsync(FitToWindow, DispatcherPriority.Loaded);
        }
    }

    /// <summary>Shows the current capture: the layers sized to its picture, its marks drawn, and its changes followed.</summary>
    private void AttachDocument()
    {
        var image = _document.Image;
        foreach (var layer in new FrameworkElement[] { Layers, Picture, CommittedLayer, DrawingLayer })
        {
            layer.Width = image.PixelWidth;
            layer.Height = image.PixelHeight;
        }

        _sampler = null;
        CommittedLayer.Attach(_document);
        DrawingLayer.Attach(_tools, _move);
        _document.Changed += OnDocumentChanged;
        _move.Changed += FollowSelection;
        ShowCrop();
        ShowPicture();
        ShowScale();
    }

    private void OnDocumentChanged()
    {
        _sampler = null;
        UpdateCommands();
        ShowCrop();
        ShowPicture();
        ShowScale();
    }

    /// <summary>The marks selected with the move tool are what Ctrl+C copies, as they are now (moved, recoloured or pasted).</summary>
    private void FollowSelection()
    {
        if (_move.SelectedMarks.Count > 0)
        {
            _copyTarget = [.. _move.SelectedMarks];
        }

        ShowFillChip();
    }

    /// <summary>When a capture in the list was taken: the time today, the day and time this week, or the date before that.</summary>
    private static string WhenTaken(DateTime taken)
    {
        var culture = CultureInfo.CurrentCulture;
        var daysAgo = (DateTime.Today - taken.Date).Days;
        return daysAgo <= 0 ? taken.ToString("t", culture)
            : daysAgo < 7 ? taken.ToString("ddd ", culture) + taken.ToString("t", culture)
            : taken.ToString("d MMM", culture);
    }

    private static string KindName(CaptureRecord record) => record.IsVideo
        ? "Video"
        : record.Kind switch
        {
            CaptureKind.Window => "Window",
            CaptureKind.LastRegion => "Last region",
            CaptureKind.FullScreen => "Full screen",
            CaptureKind.Pasted => "Pasted",
            CaptureKind.Opened => "Opened",
            _ => "Region",
        };

    /// <summary>
    /// A video plays in the default player; a screenshot opens in place of this one. Clicking the one that's open
    /// picks its picture for Ctrl+C, rather than the marks picked or drawn last.
    /// </summary>
    private void OpenRecent(CaptureRecord record)
    {
        if (record.IsVideo)
        {
            RecordingController.Play(record.Path);
        }
        else if (string.Equals(record.Path, _path, StringComparison.OrdinalIgnoreCase))
        {
            _copyTarget = [];
        }
        else
        {
            _switchTo?.Invoke(record.Path);
        }
    }

    /// <summary>A small copy of a capture for the list, or null if it can't be read (e.g. it's being written).</summary>
    private static BitmapSource? LoadThumbnail(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = 288; // twice the tile's width, so it's sharp on high-DPI screens
            image.Rotation = ImageFiles.ThumbnailRotation(path); // a photo opened from elsewhere, the right way up
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            Log.Warn($"Couldn't read a thumbnail of {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Opens the capture's folder in File Explorer, with the capture selected.</summary>
    private void ShowInExplorer()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Process.Start("explorer.exe", $"/select,\"{_path}\"");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Couldn't show {_path} in File Explorer: {ex.Message}");
        }
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void FitToWindow()
    {
        var width = Scroller.ViewportWidth > 0 ? Scroller.ViewportWidth : Scroller.ActualWidth;
        var height = Scroller.ViewportHeight > 0 ? Scroller.ViewportHeight : Scroller.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var padding = SurfaceFrame.Padding;
        var fit = Math.Min(
            (width - padding.Left - padding.Right) * DeviceScale / _document.Crop.Width,
            (height - padding.Top - padding.Bottom) * DeviceScale / _document.Crop.Height);

        // Small captures are shown at actual size rather than blown up.
        _zoom = Math.Clamp(Math.Min(1, fit), MinZoom, MaxZoom);
        _fitToWindow = true;
        ApplyZoom();
    }

    /// <summary>Zooms so the image point under <paramref name="anchor"/> (a point in the scroll area) stays put.</summary>
    private void SetZoom(double zoom, Point? anchor)
    {
        var previous = _zoom;
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _fitToWindow = false;

        var at = anchor ?? new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
        var padding = SurfaceFrame.Padding;
        var contentX = Scroller.HorizontalOffset + at.X - padding.Left;
        var contentY = Scroller.VerticalOffset + at.Y - padding.Top;
        ApplyZoom();
        Scroller.UpdateLayout();

        var ratio = _zoom / previous;
        Scroller.ScrollToHorizontalOffset(contentX * ratio + padding.Left - at.X);
        Scroller.ScrollToVerticalOffset(contentY * ratio + padding.Top - at.Y);
    }

    /// <summary>Zoom is in screen pixels per image pixel, so 100% shows the capture exactly as it was on screen.</summary>
    private void ApplyZoom()
    {
        var scale = _zoom / DeviceScale;
        SurfaceScale.ScaleX = scale;
        SurfaceScale.ScaleY = scale;
        RenderOptions.SetBitmapScalingMode(Picture, _zoom >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        DrawingLayer.DipSize = 1 / scale;
        _move.DipSize = 1 / scale;
        DrawingLayer.InvalidateVisual();
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            return;
        }

        SetZoom(_zoom * (e.Delta > 0 ? 1.25 : 0.8), e.GetPosition(Scroller));
        e.Handled = true;
    }

    private static Color? ParseColour(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return ColorConverter.ConvertFromString(text) is Color colour ? Color.FromRgb(colour.R, colour.G, colour.B) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Hex(Color colour) => $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";

    private static BitmapSource MakeNoPicture()
    {
        var picture = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4);
        picture.Freeze();
        return picture;
    }

    /// <summary>Lets the Windows Forms colour dialog sit on top of this window.</summary>
    private sealed class Win32Owner(Window window) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; } = new WindowInteropHelper(window).Handle;
    }
}
