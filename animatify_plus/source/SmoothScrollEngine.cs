using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace NeoPlugins.AnimatifyPlus;

/// <summary>
/// Vsync-synced exponential-damping smooth scroll engine for every ScrollViewer in MandaGram.
/// Uses TopLevel.RequestAnimationFrame (matches 60/120/144/165Hz automatically, zero idle cost).
/// Preserves precision trackpad inertia, Ctrl+Wheel zoom, scrollbar dragging, and auto-scroll.
/// </summary>
internal static class SmoothScrollEngine
{
    internal const double WheelStepY = 76.0;
    internal const double WheelStepX = 56.0;
    internal const double DampingSpeed = 14.0;
    internal const double StopThreshold = 0.35;
    internal const double ExternalJumpTolerance = 3.0;

    private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> States = new();

    private sealed class ScrollState
    {
        private readonly ScrollViewer _viewer;
        private readonly Action<TimeSpan> _tickCallback;
        private double _targetX;
        private double _targetY;
        private double _lastWrittenX;
        private double _lastWrittenY;
        private TimeSpan _lastTimestamp;
        private bool _hasTimestamp;
        private bool _active;

        internal ScrollState(ScrollViewer viewer)
        {
            _viewer = viewer;
            _tickCallback = OnFrame;
        }

        internal void AddDelta(double dx, double dy)
        {
            Vector cur = _viewer.Offset;
            Vector max = _viewer.ScrollBarMaximum;

            if (!_active)
            {
                _targetX = cur.X;
                _targetY = cur.Y;
                _lastWrittenX = cur.X;
                _lastWrittenY = cur.Y;
                _hasTimestamp = false;
            }
            else
            {
                // If scrollbar thumb / End / Home / auto-scroll jumped externally, resync cleanly.
                if (Math.Abs(cur.X - _lastWrittenX) > ExternalJumpTolerance)
                {
                    _targetX = cur.X;
                }
                if (Math.Abs(cur.Y - _lastWrittenY) > ExternalJumpTolerance)
                {
                    _targetY = cur.Y;
                }
            }

            if (dx != 0.0 && max.X > 0.0)
            {
                _targetX = Math.Clamp(_targetX + dx, 0.0, max.X);
            }
            if (dy != 0.0 && max.Y > 0.0)
            {
                _targetY = Math.Clamp(_targetY + dy, 0.0, max.Y);
            }

            if (!_active)
            {
                TopLevel? top = TopLevel.GetTopLevel(_viewer);
                if (top == null)
                {
                    _viewer.Offset = new Vector(_targetX, _targetY);
                    return;
                }

                _active = true;
                top.RequestAnimationFrame(_tickCallback);
            }
        }

        private void OnFrame(TimeSpan timestamp)
        {
            if (!_active)
            {
                return;
            }

            Vector cur = _viewer.Offset;
            Vector max = _viewer.ScrollBarMaximum;

            // Cancel smoothly if user dragged scrollbar or view jumped externally.
            if (Math.Abs(cur.X - _lastWrittenX) > ExternalJumpTolerance ||
                Math.Abs(cur.Y - _lastWrittenY) > ExternalJumpTolerance)
            {
                _active = false;
                _hasTimestamp = false;
                return;
            }

            _targetX = Math.Clamp(_targetX, 0.0, max.X);
            _targetY = Math.Clamp(_targetY, 0.0, max.Y);

            double dt = 1.0 / 60.0;
            if (_hasTimestamp)
            {
                double raw = (timestamp - _lastTimestamp).TotalSeconds;
                if (raw > 0.0 && raw < 0.2)
                {
                    dt = raw;
                }
            }
            _lastTimestamp = timestamp;
            _hasTimestamp = true;

            double factor = 1.0 - Math.Exp(-DampingSpeed * dt);
            double nextX = cur.X + (_targetX - cur.X) * factor;
            double nextY = cur.Y + (_targetY - cur.Y) * factor;

            bool doneX = Math.Abs(_targetX - nextX) <= StopThreshold;
            bool doneY = Math.Abs(_targetY - nextY) <= StopThreshold;

            if (doneX) nextX = _targetX;
            if (doneY) nextY = _targetY;

            _lastWrittenX = nextX;
            _lastWrittenY = nextY;
            _viewer.Offset = new Vector(nextX, nextY);

            if (doneX && doneY)
            {
                _active = false;
                _hasTimestamp = false;
                return;
            }

            TopLevel? top = TopLevel.GetTopLevel(_viewer);
            if (top == null)
            {
                _active = false;
                _hasTimestamp = false;
                return;
            }

            top.RequestAnimationFrame(_tickCallback);
        }
    }

    internal static void HandleWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        // Preserve Ctrl+Wheel zoom in galleries, images, and scaling shortcuts.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        double rawX = e.Delta.X;
        double rawY = e.Delta.Y;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && Math.Abs(rawX) < 1e-6 && Math.Abs(rawY) > 1e-6)
        {
            rawX = rawY;
            rawY = 0.0;
        }

        // Let precision trackpads / touch inertia pass through untouched (already silky 60-120Hz).
        if (!ShouldSmoothDelta(rawX) && !ShouldSmoothDelta(rawY))
        {
            return;
        }

        if (e.Source is not Visual sourceVisual)
        {
            return;
        }

        ScrollViewer? target = FindScrollableAncestor(sourceVisual, rawX, rawY);
        if (target == null)
        {
            return;
        }

        double dx = ShouldSmoothDelta(rawX) ? -rawX * WheelStepX : 0.0;
        double dy = ShouldSmoothDelta(rawY) ? -rawY * WheelStepY : 0.0;

        ScrollState state = States.GetValue(target, static sv => new ScrollState(sv));
        state.AddDelta(dx, dy);
        e.Handled = true;
    }

    public static bool ShouldSmoothDelta(double delta)
    {
        double abs = Math.Abs(delta);
        if (abs < 0.01) return false;
        // Stepped mouse wheel sends ~1.0, 2.0, -1.0, etc. Fractional sub-notch deltas are trackpads.
        return abs >= 0.85 || Math.Abs(abs - Math.Round(abs)) < 0.05;
    }

    private static ScrollViewer? FindScrollableAncestor(Visual start, double rawX, double rawY)
    {
        Visual? cur = start;
        while (cur != null)
        {
            if (cur is ScrollViewer sv && sv.IsEffectivelyVisible)
            {
                Vector max = sv.ScrollBarMaximum;
                Vector off = sv.Offset;

                bool canY = rawY != 0.0 && max.Y > 0.5 &&
                            ((rawY < 0.0 && off.Y < max.Y - 0.5) || (rawY > 0.0 && off.Y > 0.5));
                bool canX = rawX != 0.0 && max.X > 0.5 &&
                            ((rawX < 0.0 && off.X < max.X - 0.5) || (rawX > 0.0 && off.X > 0.5));

                if (canY || canX)
                {
                    return sv;
                }
            }

            cur = cur.GetVisualParent();
        }

        return null;
    }
}
