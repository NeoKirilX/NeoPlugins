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
using MandaGram.PluginSdk;

namespace NeoPlugins.Exmoji;

/// <summary>
/// Lightweight visual overlay placed over ComposerView.Input (mirrors SpellcheckUnderlineOverlay).
/// Replaces plain system emoji glyphs inside custom_emoji DraftEntity spans with their actual
/// Telegram custom emoji bitmaps directly inside the composer text field.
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

    private static MethodInfo? _getCachedStaticPathMethod;
    private static MethodInfo? _ensureStaticMethod;
    private static PropertyInfo? _customEmojiProp;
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
        _target.TextChanged += OnTextChanged;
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
            _target.TextChanged -= OnTextChanged;
            _target = null;
        }

        _spans.Clear();
        _expectedText = null;
    }

    internal void Update(object? session, string? text, List<EmojiSpan> nextSpans)
    {
        _session = session;
        _expectedText = text;
        if (!SpansEqual(_spans, nextSpans))
        {
            _spans = nextSpans;
        }

        InvalidateVisual();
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
        InvalidateVisual();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_spans.Count > 0)
        {
            InvalidateVisual();
        }
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_spans.Count > 0)
        {
            InvalidateVisual();
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_spans.Count > 0)
        {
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

                foreach (Rect r in layout.HitTestTextRange(span.Offset, span.Length))
                {
                    if (r.Width <= 0.5 || r.Height <= 0.5)
                    {
                        continue;
                    }

                    double cx = origin.X + r.Left + r.Width * 0.5;
                    double cy = origin.Y + r.Top + r.Height * 0.5;
                    double side = Math.Max(r.Height * 1.15, Math.Max(r.Width, 18.0));

                    var maskRect = new Rect(
                        origin.X + r.Left - 1.0,
                        origin.Y + r.Top - 1.0,
                        r.Width + 2.0,
                        r.Height + 2.0);

                    if (maskRect.Bottom < clip.Top - 4 || maskRect.Top > clip.Bottom + 4)
                    {
                        continue;
                    }

                    // Cover the underlying plain system emoji glyph with the composer background color.
                    context.FillRectangle(maskBrush, maskRect);

                    // Draw the actual Telegram custom emoji bitmap centered cleanly in its slot.
                    var drawRect = new Rect(cx - side * 0.5, cy - side * 0.5, side, side);
                    context.DrawImage(bmp, new Rect(bmp.Size), drawRect);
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

            // Trigger background download once if not cached yet.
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
