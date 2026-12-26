using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
namespace MusicCenter.App;

/// <summary>
/// VSync-locked exponential-damping smooth scrolling for ScrollViewer / ListBox controls.
/// Runs on TopLevel.RequestAnimationFrame with zero idle CPU and yields immediately to scrollbar drags.
/// </summary>
public static class SmoothScroll
{
    public static void Attach(ListBox list, double stepPx = 110)
    {
        list.TemplateApplied += (_, _) =>
        {
            if (list.Scroll is ScrollViewer sv) Attach(sv, stepPx);
        };
        if (list.Scroll is ScrollViewer existing) Attach(existing, stepPx);
    }

    public static void Attach(ScrollViewer sv, double stepPx = 110)
    {
        if (sv.Tag is State) return;
        var st = new State(sv, stepPx);
        sv.Tag = st;
        sv.AddHandler(InputElement.PointerWheelChangedEvent, st.OnWheel, RoutingStrategies.Tunnel);
    }

    sealed class State(ScrollViewer sv, double stepPx)
    {
        double _targetX, _targetY, _lastAppliedX, _lastAppliedY;
        bool _active;
        TimeSpan _lastTs;

        public void OnWheel(object? sender, PointerWheelEventArgs e)
        {
            if (e.Handled) return;
            var maxY = sv.ScrollBarMaximum.Y;
            var maxX = sv.ScrollBarMaximum.X;
            var horizontal = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || (maxY <= 0.5 && maxX > 0.5);
            var deltaY = horizontal ? 0 : e.Delta.Y;
            var deltaX = horizontal ? (Math.Abs(e.Delta.X) > 0.001 ? e.Delta.X : e.Delta.Y) : e.Delta.X;
            if (Math.Abs(deltaY) < 0.001 && Math.Abs(deltaX) < 0.001) return;
            if (Math.Abs(deltaY) > 0.001 && maxY <= 0.5 && maxX <= 0.5) return;

            var cur = sv.Offset;
            if (!_active || Math.Abs(cur.Y - _lastAppliedY) > 2.0 || Math.Abs(cur.X - _lastAppliedX) > 2.0)
            {
                _targetX = cur.X;
                _targetY = cur.Y;
            }

            _targetY = Math.Clamp(_targetY - deltaY * stepPx, 0, Math.Max(0, maxY));
            _targetX = Math.Clamp(_targetX - deltaX * stepPx, 0, Math.Max(0, maxX));
            e.Handled = true;

            if (!_active)
            {
                _active = true;
                _lastAppliedX = cur.X;
                _lastAppliedY = cur.Y;
                _lastTs = TimeSpan.Zero;
                RequestNext();
            }
        }

        void RequestNext()
        {
            if (TopLevel.GetTopLevel(sv) is { } tl) tl.RequestAnimationFrame(Tick);
            else _active = false;
        }

        void Tick(TimeSpan ts)
        {
            if (!_active) return;
            var cur = sv.Offset;
            // User grabbed the scrollbar or code reset Offset: yield immediately.
            if (Math.Abs(cur.Y - _lastAppliedY) > 2.5 || Math.Abs(cur.X - _lastAppliedX) > 2.5)
            {
                _active = false;
                return;
            }

            var dt = _lastTs == TimeSpan.Zero ? 1.0 / 60.0 : Math.Clamp((ts - _lastTs).TotalSeconds, 1.0 / 240.0, 0.05);
            _lastTs = ts;

            var maxY = Math.Max(0, sv.ScrollBarMaximum.Y);
            var maxX = Math.Max(0, sv.ScrollBarMaximum.X);
            _targetY = Math.Clamp(_targetY, 0, maxY);
            _targetX = Math.Clamp(_targetX, 0, maxX);

            var alpha = 1.0 - Math.Exp(-15.0 * dt);
            var nextX = cur.X + (_targetX - cur.X) * alpha;
            var nextY = cur.Y + (_targetY - cur.Y) * alpha;

            if (Math.Abs(_targetX - nextX) < 0.35 && Math.Abs(_targetY - nextY) < 0.35)
            {
                nextX = _targetX;
                nextY = _targetY;
                _active = false;
            }

            _lastAppliedX = nextX;
            _lastAppliedY = nextY;
            sv.Offset = new Vector(nextX, nextY);

            if (_active) RequestNext();
        }
    }
}
