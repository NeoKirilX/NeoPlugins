using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NeoPlugins.AnimatifyPlus;

/// <summary>
/// Vsync-synced one-shot enter/expand animations driven by TopLevel.RequestAnimationFrame.
/// Automatically adapts to 60/120/144/165Hz, cancels cleanly if re-triggered, zero idle CPU.
/// </summary>
internal static class ViewMotion
{
    private static readonly ConditionalWeakTable<Control, MotionState> Active = new();
    private static readonly ConditionalWeakTable<Control, Dictionary<string, string>> PrevSubtitles = new();

    private sealed class MotionState
    {
        internal int Generation;
    }

    internal static void AnimateEnter(
        Control target,
        double fromOpacity = 0.0,
        double fromX = 0.0,
        double fromY = 12.0,
        double durationSeconds = 0.23)
    {
        TopLevel? top = TopLevel.GetTopLevel(target);
        if (top == null)
        {
            // Control may be freshly constructed and not yet in the visual tree — wait one frame!
            EventHandler<VisualTreeAttachmentEventArgs>? onAttach = null;
            onAttach = (_, _) =>
            {
                target.AttachedToVisualTree -= onAttach;
                AnimateEnter(target, fromOpacity, fromX, fromY, durationSeconds);
            };
            target.AttachedToVisualTree += onAttach;
            return;
        }

        MotionState state = Active.GetValue(target, static _ => new MotionState());
        int gen = ++state.Generation;

        TranslateTransform tt = EnsureTranslate(target);
        target.Opacity = fromOpacity;
        tt.X = fromX;
        tt.Y = fromY;

        TimeSpan start = TimeSpan.Zero;
        bool hasStart = false;

        void Tick(TimeSpan now)
        {
            if (state.Generation != gen) return;
            if (!hasStart)
            {
                start = now;
                hasStart = true;
            }

            double t = Math.Clamp((now - start).TotalSeconds / Math.Max(0.05, durationSeconds), 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0); // CubicEaseOut

            target.Opacity = fromOpacity + (1.0 - fromOpacity) * ease;
            tt.X = fromX * (1.0 - ease);
            tt.Y = fromY * (1.0 - ease);

            if (t >= 1.0)
            {
                target.Opacity = 1.0;
                tt.X = 0.0;
                tt.Y = 0.0;
                return;
            }

            TopLevel? tl = TopLevel.GetTopLevel(target);
            tl?.RequestAnimationFrame(Tick);
        }

        top.RequestAnimationFrame(Tick);
    }

    internal static void AnimateExpandSubtitle(Control rowContainer, Control subtitle, double fromHeight = 44.0, double durationSeconds = 0.24)
    {
        TopLevel? top = TopLevel.GetTopLevel(rowContainer) ?? TopLevel.GetTopLevel(subtitle);
        if (top == null) return;

        MotionState state = Active.GetValue(subtitle, static _ => new MotionState());
        int gen = ++state.Generation;

        TranslateTransform tt = EnsureTranslate(subtitle);
        subtitle.Opacity = 0.0;
        tt.Y = -5.0;

        rowContainer.Measure(new Size(
            rowContainer.Bounds.Width > 10 ? rowContainer.Bounds.Width : double.PositiveInfinity,
            double.PositiveInfinity));
        double targetHeight = Math.Max(fromHeight, rowContainer.DesiredSize.Height);
        bool animateHeight = targetHeight > fromHeight + 2.0;

        if (animateHeight)
        {
            rowContainer.MaxHeight = fromHeight;
        }

        TimeSpan start = TimeSpan.Zero;
        bool hasStart = false;

        void Tick(TimeSpan now)
        {
            if (state.Generation != gen)
            {
                if (animateHeight) rowContainer.MaxHeight = double.PositiveInfinity;
                return;
            }

            if (!hasStart)
            {
                start = now;
                hasStart = true;
            }

            double t = Math.Clamp((now - start).TotalSeconds / Math.Max(0.05, durationSeconds), 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0);

            subtitle.Opacity = ease;
            tt.Y = -5.0 * (1.0 - ease);
            if (animateHeight)
            {
                rowContainer.MaxHeight = fromHeight + (targetHeight - fromHeight) * ease;
            }

            if (t >= 1.0)
            {
                subtitle.Opacity = 1.0;
                tt.Y = 0.0;
                if (animateHeight)
                {
                    rowContainer.MaxHeight = double.PositiveInfinity;
                }
                return;
            }

            TopLevel? tl = TopLevel.GetTopLevel(subtitle) ?? TopLevel.GetTopLevel(rowContainer);
            if (tl == null)
            {
                subtitle.Opacity = 1.0;
                tt.Y = 0.0;
                if (animateHeight) rowContainer.MaxHeight = double.PositiveInfinity;
                return;
            }

            tl.RequestAnimationFrame(Tick);
        }

        top.RequestAnimationFrame(Tick);
    }

    internal static void AnimatePrivacyRows(Control privacyPane)
    {
        Dictionary<string, string> prev = PrevSubtitles.GetValue(privacyPane, static _ => new Dictionary<string, string>(StringComparer.Ordinal));
        bool isFirstPass = prev.Count == 0;

        try
        {
            // Find every card row inside PrivacyPane: typically Grid/StackPanel with 2 TextBlocks (title + subtitle).
            foreach (Visual v in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(privacyPane))
            {
                if (v is not Control rowCtrl) continue;
                if (rowCtrl is not Button && rowCtrl is not Border) continue;

                TextBlock? titleTb = null;
                TextBlock? subTb = null;
                int tbCount = 0;

                foreach (Visual child in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(rowCtrl))
                {
                    if (child is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
                    {
                        tbCount++;
                        if (titleTb == null) titleTb = tb;
                        else if (subTb == null) subTb = tb;
                    }
                }

                if (tbCount < 2 || titleTb == null || subTb == null) continue;
                string key = titleTb.Text ?? "";
                string val = subTb.Text ?? "";
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(val)) continue;

                bool changed = !prev.TryGetValue(key, out string? oldVal) || !string.Equals(oldVal, val, StringComparison.Ordinal);
                prev[key] = val;

                if (!isFirstPass && changed)
                {
                    AnimateExpandSubtitle(rowCtrl, subTb, fromHeight: Math.Max(42.0, rowCtrl.Bounds.Height * 0.72), durationSeconds: 0.24);
                }
            }
        }
        catch { }
    }

    private static TranslateTransform EnsureTranslate(Control target)
    {
        if (target.RenderTransform is TranslateTransform existing)
        {
            return existing;
        }

        if (target.RenderTransform is TransformGroup group)
        {
            foreach (Transform t in group.Children)
            {
                if (t is TranslateTransform tt) return tt;
            }
            var added = new TranslateTransform();
            group.Children.Add(added);
            return added;
        }

        var created = new TranslateTransform();
        target.RenderTransform = created;
        return created;
    }
}
