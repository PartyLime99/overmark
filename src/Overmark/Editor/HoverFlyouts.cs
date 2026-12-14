using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Overmark.Platform;

namespace Overmark.Editor;

/// <summary>
/// Pops a dock button's flyout up above it when the mouse rests on the button, so another tool in its group is one move
/// away, and puts it away once the mouse has left both the button and the flyout. Moving from one button to the next
/// while a flyout is up swaps straight to the next one's.
/// </summary>
/// <remarks>
/// The flyouts stay open by themselves (StaysOpen), so the mouse isn't captured while one is up. Whether the mouse is
/// on a button or its flyout comes from where the pointer is, not from mouse-over events: a flyout's window (with its
/// shadow) appearing near the pointer would otherwise read as the mouse leaving the button, and it would flicker.
/// </remarks>
internal sealed class HoverFlyouts
{
    // Long enough that sweeping the mouse along the dock doesn't flash every flyout; short enough to feel immediate.
    private static readonly TimeSpan OpenAfter = TimeSpan.FromMilliseconds(120);

    // Covers a wobble off the edge.
    private static readonly TimeSpan CloseAfter = TimeSpan.FromMilliseconds(300);

    private readonly List<(FrameworkElement Button, Popup Flyout)> _flyouts = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private (FrameworkElement Button, Popup Flyout, DateTime Since)? _waiting;
    private DateTime? _awaySince;

    public HoverFlyouts() => _timer.Tick += (_, _) => Tick();

    public bool AnyOpen => _flyouts.Any(f => f.Flyout.IsOpen);

    /// <summary>
    /// Makes <paramref name="flyout"/> pop up centred above <paramref name="button"/> (or <paramref name="below"/> it, for
    /// a button at the top of the window), when the mouse rests on it.
    /// </summary>
    public void Add(FrameworkElement button, Popup flyout, bool below = false)
    {
        flyout.PlacementTarget = button;
        flyout.Placement = below ? PlacementMode.Bottom : PlacementMode.Top;
        flyout.Opened += (_, _) => flyout.Dispatcher.BeginInvoke(() => Centre(flyout, button), DispatcherPriority.Loaded);
        _flyouts.Add((button, flyout));
        button.MouseEnter += (_, _) =>
        {
            if (flyout.IsOpen || Mouse.LeftButton == MouseButtonState.Pressed)
            {
                return;
            }

            if (AnyOpen)
            {
                Open(flyout);
                return;
            }

            _waiting = (button, flyout, DateTime.UtcNow);
            _timer.Start();
        };
    }

    /// <summary>Opens <paramref name="flyout"/>, closing any other.</summary>
    public void Open(Popup flyout)
    {
        _waiting = null;
        foreach (var (_, other) in _flyouts.Where(f => f.Flyout != flyout))
        {
            other.IsOpen = false;
        }

        if (flyout.IsOpen)
        {
            return;
        }

        // Centred on the button. Top (and Bottom) line up the left edges, or the right edges where Windows drops menus to the left
        // (the "right-handed" setting, common on touch screens), so shift by half the difference in width one way or the
        // other. Centre puts right anything this gets wrong once it's up.
        var button = (FrameworkElement)flyout.PlacementTarget;
        flyout.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var half = (button.ActualWidth - flyout.Child.DesiredSize.Width) / 2;
        flyout.HorizontalOffset = SystemParameters.MenuDropAlignment ? -half : half;
        flyout.IsOpen = true;
        _awaySince = null;
        _timer.Start();
    }

    public void CloseAll()
    {
        _waiting = null;
        foreach (var (_, flyout) in _flyouts)
        {
            flyout.IsOpen = false;
        }
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        if (_waiting is { } waiting && now - waiting.Since >= OpenAfter)
        {
            _waiting = null;
            if (waiting.Button.IsEnabled && Mouse.LeftButton == MouseButtonState.Released && Contains(ScreenBounds(waiting.Button)))
            {
                Open(waiting.Flyout);
            }
        }

        var open = _flyouts.FirstOrDefault(f => f.Flyout.IsOpen);
        if (open.Flyout is null)
        {
            _awaySince = null;
            if (_waiting is null)
            {
                _timer.Stop();
            }

            return;
        }

        if (IsOverEither(open.Button, open.Flyout))
        {
            _awaySince = null;
        }
        else if (_awaySince is null)
        {
            _awaySince = now;
        }
        else if (now - _awaySince >= CloseAfter)
        {
            _awaySince = null;
            open.Flyout.IsOpen = false;
        }
    }

    /// <summary>Moves the open flyout sideways so its card's middle is over the button's.</summary>
    private static void Centre(Popup flyout, FrameworkElement button)
    {
        if (!flyout.IsOpen || flyout.Child is not FrameworkElement card || PresentationSource.FromVisual(card) is null)
        {
            return;
        }

        var cardBounds = ScreenBounds(card);
        var buttonBounds = ScreenBounds(button);
        if (cardBounds.IsEmpty || buttonBounds.IsEmpty)
        {
            return;
        }

        // Screen pixels to the button's DIPs.
        var shift = (buttonBounds.Left + buttonBounds.Width / 2 - (cardBounds.Left + cardBounds.Width / 2)) / VisualTreeHelper.GetDpi(button).DpiScaleX;
        if (Math.Abs(shift) >= 1)
        {
            flyout.HorizontalOffset += shift;
        }
    }

    /// <summary>
    /// Whether the pointer is on the button, on the flyout's card, or in between: the box round both, so crossing the
    /// gap between them doesn't count as leaving.
    /// </summary>
    private static bool IsOverEither(FrameworkElement button, Popup flyout)
    {
        var buttonBounds = ScreenBounds(button);
        // The card's own bounds leave out the margin round it that the popup keeps for its shadow.
        if (flyout.Child is not FrameworkElement card || PresentationSource.FromVisual(card) is null)
        {
            return Contains(buttonBounds);
        }

        var bounds = ScreenBounds(card);
        bounds.Union(buttonBounds);
        return Contains(bounds);
    }

    private static Rect ScreenBounds(FrameworkElement element)
    {
        if (PresentationSource.FromVisual(element) is null)
        {
            return Rect.Empty;
        }

        return new Rect(element.PointToScreen(new Point(0, 0)), element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
    }

    private static bool Contains(Rect bounds)
    {
        var pointer = Pointer.Position;
        return !bounds.IsEmpty && bounds.Contains(new Point(pointer.X, pointer.Y));
    }
}
