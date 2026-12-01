using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Overmark.Editor;

/// <summary>
/// Pops a dock button's flyout up when the mouse rests on the button, so another tool in its group is one move away,
/// and puts it away once the mouse has left both the button and the flyout. Moving from one button to the next while a
/// flyout is up swaps straight to the next one's.
/// </summary>
/// <remarks>The flyouts stay open by themselves (StaysOpen), so the mouse isn't captured while one is up.</remarks>
internal sealed class HoverFlyouts
{
    // Long enough that sweeping the mouse along the dock doesn't flash every flyout; short enough to feel immediate.
    private static readonly TimeSpan OpenAfter = TimeSpan.FromMilliseconds(120);

    // Covers the gap between a button and its flyout, and a wobble off the edge.
    private static readonly TimeSpan CloseAfter = TimeSpan.FromMilliseconds(350);

    private readonly List<(UIElement Button, Popup Flyout)> _flyouts = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private (UIElement Button, Popup Flyout, DateTime Since)? _waiting;
    private DateTime? _awaySince;

    public HoverFlyouts() => _timer.Tick += (_, _) => Tick();

    public void Add(UIElement button, Popup flyout)
    {
        _flyouts.Add((button, flyout));
        button.MouseEnter += (_, _) =>
        {
            if (flyout.IsOpen)
            {
                return;
            }

            if (_flyouts.Any(f => f.Flyout.IsOpen))
            {
                Open(flyout);
                return;
            }

            _waiting = (button, flyout, DateTime.UtcNow);
            _timer.Start();
        };
        button.MouseLeave += (_, _) =>
        {
            if (_waiting?.Flyout == flyout)
            {
                _waiting = null;
            }
        };
        flyout.Opened += (_, _) =>
        {
            _awaySince = null;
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

        flyout.IsOpen = true;
    }

    public void CloseAll()
    {
        _waiting = null;
        foreach (var (_, flyout) in _flyouts)
        {
            flyout.IsOpen = false;
        }
    }

    public bool AnyOpen => _flyouts.Any(f => f.Flyout.IsOpen);

    private void Tick()
    {
        var now = DateTime.UtcNow;
        if (_waiting is { } waiting && now - waiting.Since >= OpenAfter)
        {
            _waiting = null;
            if (waiting.Button.IsMouseOver && waiting.Button.IsEnabled && Mouse.LeftButton == MouseButtonState.Released)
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

        if (open.Button.IsMouseOver || open.Flyout.Child?.IsMouseOver == true)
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
}
