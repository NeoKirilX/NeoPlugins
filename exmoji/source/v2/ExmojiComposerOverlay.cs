using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NeoPlugins.Exmoji;

/// <summary>
/// Lightweight visual overlay placed over ComposerView.Input (mirrors SpellcheckUnderlineOverlay).
/// Fixes:
/// - No LayoutUpdated InvalidateVisual loop (tracks exact presenter origin/bounds/scroll).
/// - Tight non-overlapping sizing so adjacent emojis never stick together.
/// - Rounded clip matching Telegram custom emoji corners.
/// - Cached reflection accessors so Render() runs fast with minimal allocations.
/// </summary>
internal sealed class ExmojiComposerOverlay : Control
{
    internal readonly record struct EmojiSpan(int Offset, int Length, long EmojiId);

    private static readonly ConcurrentDictionary<string, Bitmap> BitmapCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<long, byte> LoadingIds = new();
    private const int MaxCachedBitmaps = 128;

    private TextBox? _target;
    private TextPresenter? _presenter;
    private ScrollViewer? _scrollViewer;
    private object? _session;
    private List<EmojiSpan> _spans = new();
    private string? _expectedText;

    // Geometry guards to avoid Avalonia "Layout cycle detected"
    private Point _lastOrigin;
    private Rect _lastBounds;
    private Vector _lastScrollOffset;
    private bool _hasGeometry;

    private static PropertyInfo? _customEmojiProp;
    private static MethodInfo? _getCachedStaticPathMethod;
    private static MethodInfo? _ensureStaticMethod;
    private static PropertyInfo? _stampProp;

    public ExmojiComposerOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    internal void Attach(TextBox textBox)
    {
        if (ReferenceEquals(_target, textBox))
        {
            return;
        }

        Detach();
        _target = textBox;
        _target.TemplateApplied += OnTemplateApplied;
        _target.LayoutUpdated += OnLayoutUpdated;
        BindTemplateParts();
    }

    internal void Detach()
    {
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
        }

        _presenter = null;

        if (_target != null)
        {
            _target.TemplateApplied -= OnTemplateApplied;
            _target.LayoutUpdated -= OnLayoutUpdated;
            _target = null;
        }

        _spans.Clear();
        _expectedText = null;
        _hasGeometry = false;
    }

    internal void Update(object? session, string? text, List<EmojiSpan> nextSpans)
    {
        bool changed = !ReferenceEquals(_session, session) ||
                       !string.Equals(_expectedText, text, StringComparison.Ordinal) ||
                       !SpansEqual(_spans, nextSpans);
        _session = session;
        _expectedText = text;
        if (!SpansEqual(_spans, nextSpans))
        {
            _spans = nextSpans;
        }

        if (changed)
        {
            InvalidateVisual();
        }
    }

    private static bool SpansEqual(List<EmojiSpan> a, List<EmojiSpan> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    private void OnTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        BindTemplateParts();
        _hasGeometry = false;
        if (_spans.Count > 0)
        {
            InvalidateVisual();
        }
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        // Only repaint if presenter origin, bounds, or scroll offset actually moved!
        if (_spans.Count == 0 || _presenter == null)
        {
            return;
        }

        Point? origin = _presenter.TranslatePoint(default, this);
        Vector scroll = _scrollViewer?.Offset ?? default;
        Rect bounds = Bounds;
        if (!origin.HasValue)
        {
            return;
        }

        if (!_hasGeometry || origin.Value != _lastOrigin || bounds != _lastBounds || scroll != _lastScrollOffset)
        {
            _lastOrigin = origin.Value;
            _lastBounds = bounds;
            _lastScrollOffset = scroll;
            _hasGeometry = true;
            InvalidateVisual();
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_spans.Count > 0)
        {
            _lastScrollOffset = _scrollViewer?.Offset ?? default;
            InvalidateVisual();
        }
    }

    private void BindTemplateParts()
    {
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
        }

        _presenter = null;
        if (_target == null)
        {
            return;
        }

        _presenter = _target.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        _scrollViewer = _target.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged += OnScrollChanged;
        }
    }

    public override void Render(DrawingContext context)
    {
        if (_spans.Count == 0 || _target == null || _session == null)
        {
            return;
        }

        if (_presenter == null)
        {
            BindTemplateParts();
        }

        TextLayout? layout = _presenter?.TextLayout;
        string? text = _presenter?.Text;
        if (layout == null || string.IsNullOrEmpty(text) || !string.Equals(text, _expectedText, StringComparison.Ordinal))
        {
            return;
        }

        Point? originNullable = _presenter!.TranslatePoint(default, this);
        if (!originNullable.HasValue)
        {
            return;
        }

        Point origin = originNullable.Value;
        _lastOrigin = origin;
        _lastBounds = Bounds;
        _lastScrollOffset = _scrollViewer?.Offset ?? default;
        _hasGeometry = true;

        Rect clip = new(Bounds.Size);
        if (_scrollViewer != null)
        {
            Point? svOrigin = _scrollViewer.TranslatePoint(default, this);
            if (svOrigin.HasValue)
            {
                clip = new Rect(svOrigin.Value, _scrollViewer.Bounds.Size);
            }
        }

        IBrush maskBrush = ResolveMaskBrush(_target);
        int selStart = Math.Min(_target.SelectionStart, _target.SelectionEnd);
        int selEnd = Math.Max(_target.SelectionStart, _target.SelectionEnd);
        IBrush? selBrush = selEnd > selStart ? ResolveAccentSelectionBrush() : null;

        using (context.PushClip(clip))
        {
            foreach (EmojiSpan span in _spans)
            {
                if (span.Offset < 0 || span.Length <= 0 || span.Offset > text.Length - span.Length)
                {
                    continue;
                }

                Bitmap? bmp = ResolveEmojiBitmap(span.EmojiId);
                if (bmp == null)
                {
                    continue;
                }

                bool selected = selBrush != null && span.Offset < selEnd && (span.Offset + span.Length) > selStart;

                foreach (Rect r in layout.HitTestTextRange(span.Offset, span.Length))
                {
                    if (r.Width <= 0.5 || r.Height <= 0.5)
                    {
                        continue;
                    }

                    var maskRect = new Rect(
                        origin.X + r.Left,
                        origin.Y + r.Top,
                        r.Width,
                        r.Height);

                    if (maskRect.Bottom < clip.Top - 4 || maskRect.Top > clip.Bottom + 4)
                    {
                        continue;
                    }

                    // Keep emoji strictly inside its slot with clean spacing so adjacent bears never overlap!
                    double maxSide = Math.Min(r.Height, r.Width > 6.0 ? r.Width - 2.0 : r.Width);
                    double side = Math.Max(12.0, maxSide);
                    double cx = origin.X + r.Left + r.Width * 0.5;
                    double cy = origin.Y + r.Top + r.Height * 0.5;
                    var drawRect = new Rect(cx - side * 0.5, cy - side * 0.5, side, side);
                    double corner = Math.Round(side * 0.22, 1);

                    // Cover underlying plain glyph cleanly within its exact box.
                    context.FillRectangle(maskBrush, maskRect);

                    // Draw rounded custom emoji bitmap.
                    using (context.PushClip(new RoundedRect(drawRect, corner)))
                    {
                        context.DrawImage(bmp, new Rect(bmp.Size), drawRect);
                        if (selected && selBrush != null)
                        {
                            context.FillRectangle(selBrush, drawRect);
                        }
                    }
                }
            }
        }
    }

    private IBrush ResolveMaskBrush(Control input)
    {
        Visual? cur = input;
        while (cur != null)
        {
            IBrush? bg = cur switch
            {
                TemplatedControl tc => tc.Background,
                Panel p => p.Background,
                Border b => b.Background,
                _ => null,
            };

            if (bg is ISolidColorBrush solid && solid.Color.A >= 240 && solid.Opacity >= 0.95)
            {
                return bg;
            }

            cur = cur.GetVisualParent();
        }

        if (this.TryFindResource("MaterialSurfaceContainerHighBrush", ActualThemeVariant, out object? res) && res is IBrush rb)
        {
            return rb;
        }

        return new SolidColorBrush(Color.FromRgb(18, 28, 33));
    }

    private IBrush ResolveAccentSelectionBrush()
    {
        if (this.TryFindResource("MaterialPrimaryBrush", ActualThemeVariant, out object? res) && res is ISolidColorBrush primary)
        {
            return new SolidColorBrush(Color.FromArgb(90, primary.Color.R, primary.Color.G, primary.Color.B));
        }

        return new SolidColorBrush(Color.FromArgb(90, 52, 199, 123));
    }

    private Bitmap? ResolveEmojiBitmap(long emojiId)
    {
        if (_session == null || emojiId <= 0)
        {
            return null;
        }

        try
        {
            _customEmojiProp ??= _session.GetType().GetProperty("CustomEmoji", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object? store = _customEmojiProp?.GetValue(_session);
            if (store == null)
            {
                return null;
            }

            _getCachedStaticPathMethod ??= store.GetType().GetMethod("GetCachedStaticPath", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            string? path = _getCachedStaticPathMethod?.Invoke(store, new object[] { emojiId }) as string;

            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                if (BitmapCache.TryGetValue(path, out Bitmap? cached))
                {
                    return cached;
                }

                if (BitmapCache.Count >= MaxCachedBitmaps)
                {
                    BitmapCache.Clear();
                }

                try
                {
                    using var stream = File.OpenRead(path);
                    Bitmap bmp = Bitmap.DecodeToWidth(stream, 64, BitmapInterpolationMode.HighQuality);
                    BitmapCache[path] = bmp;
                    return bmp;
                }
                catch
                {
                    return null;
                }
            }

            if (LoadingIds.TryAdd(emojiId, 0))
            {
                _stampProp ??= _session.GetType().GetProperty("Stamp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _ensureStaticMethod ??= store.GetType().GetMethod("EnsureStaticAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object? stamp = _stampProp?.GetValue(_session);
                if (stamp != null && _ensureStaticMethod != null)
                {
                    object? taskObj = _ensureStaticMethod.Invoke(store, new object[] { stamp, emojiId, CancellationToken.None });
                    if (taskObj is Task task)
                    {
                        _ = task.ContinueWith(_ =>
                        {
                            LoadingIds.TryRemove(emojiId, out byte _);
                            Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
                        }, TaskScheduler.Default);
                    }
                    else
                    {
                        LoadingIds.TryRemove(emojiId, out byte _);
                    }
                }
                else
                {
                    LoadingIds.TryRemove(emojiId, out byte _);
                }
            }
        }
        catch
        {
            LoadingIds.TryRemove(emojiId, out byte _);
        }

        return null;
    }
}
