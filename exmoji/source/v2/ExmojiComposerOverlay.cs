using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NeoPlugins.Exmoji;

/// <summary>
/// Visual overlay placed over ComposerView.Input (mirrors SpellcheckUnderlineOverlay).
/// Features:
/// - Live animated custom emojis (TGS / WebM / GIF) via MandaGram's SharedMotionHub.
/// - Clean horizontal gap between adjacent emojis (no overlap).
/// - Instant selection highlight matching the exact TextBox.SelectionBrush (3-pass render).
/// - No LayoutUpdated InvalidateVisual loop (tracks exact presenter origin/bounds/scroll).
/// - Cached reflection accessors for minimal overhead.
/// </summary>
internal sealed class ExmojiComposerOverlay : Control
{
    internal readonly record struct EmojiSpan(int Offset, int Length, long EmojiId);

    private sealed class AnimSlot
    {
        internal readonly ExmojiComposerOverlay Owner;
        internal readonly CancellationTokenSource Cts = new();
        internal Bitmap? CurrentFrame;
        internal IDisposable? CurrentLease;
        internal bool Disposed;

        internal AnimSlot(ExmojiComposerOverlay owner)
        {
            Owner = owner;
        }

        internal void OnLease<TLease>(TLease lease) where TLease : class, IDisposable
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => OnLease(lease), DispatcherPriority.Render);
                return;
            }

            if (Disposed || Cts.IsCancellationRequested || Owner._target == null)
            {
                lease.Dispose();
                return;
            }

            Bitmap? bmp = null;
            try
            {
                bmp = _leaseValueProp?.GetValue(lease) as Bitmap;
            }
            catch
            {
                lease.Dispose();
                return;
            }

            if (bmp == null)
            {
                lease.Dispose();
                return;
            }

            IDisposable? prev = CurrentLease;
            CurrentLease = lease;
            CurrentFrame = bmp;
            RetireLease(prev, Owner);
            Owner.InvalidateVisual();
        }

        internal void DisposeSlot()
        {
            if (Disposed)
            {
                return;
            }

            Disposed = true;
            try { Cts.Cancel(); } catch { }
            IDisposable? prev = CurrentLease;
            CurrentLease = null;
            CurrentFrame = null;
            RetireLease(prev, Owner);
            try { Cts.Dispose(); } catch { }
        }
    }

    private static readonly ConcurrentDictionary<string, Bitmap> BitmapCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<long, byte> LoadingStaticIds = new();
    private static readonly SemaphoreSlim ComposerWorkers = new(2, 2);
    private const int MaxCachedBitmaps = 128;

    private TextBox? _target;
    private TextPresenter? _presenter;
    private ScrollViewer? _scrollViewer;
    private object? _session;
    private object? _media;
    private List<EmojiSpan> _spans = new();
    private string? _expectedText;
    private readonly Dictionary<long, AnimSlot> _animSlots = new();

    // Geometry guards to avoid Avalonia "Layout cycle detected"
    private Point _lastOrigin;
    private Rect _lastBounds;
    private Vector _lastScrollOffset;
    private bool _hasGeometry;

    // Cached reflection members
    private static bool _hubResolved;
    private static PropertyInfo? _customEmojiProp;
    private static MethodInfo? _getCachedStaticPathMethod;
    private static MethodInfo? _ensureStaticMethod;
    private static MethodInfo? _getAsyncMethod;
    private static PropertyInfo? _stampProp;
    private static MethodInfo? _isMotionMethod;
    private static MethodInfo? _subscribeMethod;
    private static Type? _leaseDelegateType;
    private static Type? _leaseType;
    private static PropertyInfo? _leaseValueProp;
    private static MethodInfo? _leaseRetireMethod;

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
        _target.PropertyChanged += OnTargetPropertyChanged;
        _target.ActualThemeVariantChanged += OnThemeVariantChanged;
        BindTemplateParts();
    }

    internal void Detach()
    {
        ClearAnimSlots();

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
            _target.PropertyChanged -= OnTargetPropertyChanged;
            _target.ActualThemeVariantChanged -= OnThemeVariantChanged;
            _target = null;
        }

        _spans.Clear();
        _expectedText = null;
        _hasGeometry = false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ClearAnimSlots();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_spans.Count > 0 && _session != null)
        {
            SyncAnimSlots();
            InvalidateVisual();
        }
    }

    internal void Update(object? session, object? media, string? text, List<EmojiSpan> nextSpans)
    {
        bool sessionChanged = !ReferenceEquals(_session, session);
        bool changed = sessionChanged ||
                       !ReferenceEquals(_media, media) ||
                       !string.Equals(_expectedText, text, StringComparison.Ordinal) ||
                       !SpansEqual(_spans, nextSpans);
        _session = session;
        _media = media;
        _expectedText = text;
        if (!SpansEqual(_spans, nextSpans))
        {
            _spans = nextSpans;
        }

        if (sessionChanged)
        {
            ClearAnimSlots();
        }

        if (_session == null || _spans.Count == 0)
        {
            ClearAnimSlots();
        }
        else if (changed)
        {
            SyncAnimSlots();
        }

        if (changed)
        {
            InvalidateVisual();
        }
    }

    private void ClearAnimSlots()
    {
        if (_animSlots.Count == 0)
        {
            return;
        }

        foreach (AnimSlot slot in _animSlots.Values)
        {
            slot.DisposeSlot();
        }

        _animSlots.Clear();
    }

    private void SyncAnimSlots()
    {
        if (_session == null || _target == null)
        {
            ClearAnimSlots();
            return;
        }

        var wanted = new HashSet<long>();
        foreach (EmojiSpan s in _spans)
        {
            if (s.EmojiId > 0)
            {
                wanted.Add(s.EmojiId);
            }
        }

        if (_animSlots.Count > 0)
        {
            List<long>? remove = null;
            foreach (long id in _animSlots.Keys)
            {
                if (!wanted.Contains(id))
                {
                    (remove ??= new List<long>()).Add(id);
                }
            }

            if (remove != null)
            {
                foreach (long id in remove)
                {
                    _animSlots[id].DisposeSlot();
                    _animSlots.Remove(id);
                }
            }
        }

        foreach (long id in wanted)
        {
            if (!_animSlots.ContainsKey(id))
            {
                var slot = new AnimSlot(this);
                _animSlots[id] = slot;
                _ = StartAnimSlotAsync(_session, _media, id, slot);
            }
        }
    }

    private static void EnsureHubReflection()
    {
        if (_hubResolved)
        {
            return;
        }

        _hubResolved = true;
        try
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != "MandaGram.Desktop")
                {
                    continue;
                }

                Type? framesType = asm.GetType("MandaGram.Desktop.Features.Conversation.ChatMediaFrames");
                _isMotionMethod = framesType?.GetMethod("IsMotion", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, new[] { typeof(string) });

                Type? hubType = asm.GetType("MandaGram.Desktop.DesignSystem.Motion.SharedMotionHub");
                _subscribeMethod = hubType?.GetMethod("SubscribeAsync", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_subscribeMethod != null)
                {
                    ParameterInfo[] ps = _subscribeMethod.GetParameters();
                    if (ps.Length == 8)
                    {
                        _leaseDelegateType = ps[6].ParameterType;
                        _leaseType = _leaseDelegateType.GetGenericArguments()[0];
                        _leaseValueProp = _leaseType.GetProperty("Value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        _leaseRetireMethod = _leaseType.GetMethod("Retire", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }
                }

                break;
            }
        }
        catch
        {
            _subscribeMethod = null;
        }
    }

    private static void RetireLease(IDisposable? lease, Visual? visual)
    {
        if (lease == null)
        {
            return;
        }

        try
        {
            if (_leaseRetireMethod != null)
            {
                _leaseRetireMethod.Invoke(lease, new object?[] { visual });
                return;
            }
        }
        catch { }

        try { lease.Dispose(); } catch { }
    }

    private async Task StartAnimSlotAsync(object session, object? media, long emojiId, AnimSlot slot)
    {
        try
        {
            EnsureHubReflection();
            if (_subscribeMethod == null || _leaseDelegateType == null || _leaseType == null || _isMotionMethod == null)
            {
                return;
            }

            _customEmojiProp ??= session.GetType().GetProperty("CustomEmoji", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _stampProp ??= session.GetType().GetProperty("Stamp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object? store = _customEmojiProp?.GetValue(session);
            object? stamp = _stampProp?.GetValue(session);
            if (store == null || stamp == null)
            {
                return;
            }

            if (_getAsyncMethod == null)
            {
                _getAsyncMethod = store.GetType()
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "GetAsync" && m.GetParameters().Length == 3);
            }

            if (_getAsyncMethod == null)
            {
                return;
            }

            if (_getAsyncMethod.Invoke(store, new object[] { stamp, emojiId, slot.Cts.Token }) is not Task getTask)
            {
                return;
            }

            await getTask.ConfigureAwait(false);
            if (slot.Disposed || slot.Cts.IsCancellationRequested)
            {
                return;
            }

            object? resultObj = getTask.GetType().GetProperty("Result")?.GetValue(getTask);
            if (resultObj == null)
            {
                return;
            }

            Type rt = resultObj.GetType();
            string? originalPath = rt.GetField("Item1")?.GetValue(resultObj) as string;
            string? previewPath = rt.GetField("Item2")?.GetValue(resultObj) as string;

            if (!string.IsNullOrEmpty(previewPath) && File.Exists(previewPath) && !BitmapCache.ContainsKey(previewPath))
            {
                TryDecodeStatic(previewPath);
                Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
            }

            if (string.IsNullOrEmpty(originalPath) || !File.Exists(originalPath))
            {
                return;
            }

            bool isMotion = _isMotionMethod.Invoke(null, new object[] { originalPath }) is true;
            if (!isMotion)
            {
                if (!BitmapCache.ContainsKey(originalPath))
                {
                    TryDecodeStatic(originalPath);
                    Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
                }

                return;
            }

            MethodInfo closedHandler = typeof(AnimSlot)
                .GetMethod(nameof(AnimSlot.OnLease), BindingFlags.Instance | BindingFlags.NonPublic)!
                .MakeGenericMethod(_leaseType);
            Delegate onFrame = Delegate.CreateDelegate(_leaseDelegateType, slot, closedHandler);

            // side = 32 -> ChatMediaFrames decodes up to 64px (razor sharp for composer, low RAM).
            object? subObj = _subscribeMethod.Invoke(null, new object?[]
            {
                originalPath,
                32,
                1.0,
                null,
                ComposerWorkers,
                media,
                onFrame,
                slot.Cts.Token
            });

            if (subObj is Task subTask)
            {
                await subTask.ConfigureAwait(false);
            }
        }
        catch
        {
            // Keep static fallback cleanly on cancellation or transient media error.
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

    private void OnTargetPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_spans.Count == 0)
        {
            return;
        }

        if (e.Property == TextBox.SelectionStartProperty ||
            e.Property == TextBox.SelectionEndProperty ||
            e.Property == TextBox.CaretIndexProperty ||
            e.Property == TextBox.SelectionBrushProperty ||
            e.Property == TextBox.SelectionForegroundBrushProperty ||
            e.Property == InputElement.IsFocusedProperty ||
            e.Property == TextBox.TextProperty)
        {
            InvalidateVisual();
        }
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        if (_spans.Count > 0)
        {
            InvalidateVisual();
        }
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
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
        bool hasSelection = selEnd > selStart && _target.IsFocused;
        IBrush? selBrush = hasSelection ? ResolveThemeSelectionBrush(_target) : null;
        double selOverlayOpacity = selBrush != null ? ComputeOverlayOpacity(selBrush) : 0.45;

        var slots = new List<(Rect MaskRect, Rect DrawRect, double Corner, Bitmap Bmp, bool Selected)>();
        foreach (EmojiSpan span in _spans)
        {
            if (span.Offset < 0 || span.Length <= 0 || span.Offset > text.Length - span.Length)
            {
                continue;
            }

            Bitmap? bmp = null;
            if (_animSlots.TryGetValue(span.EmojiId, out AnimSlot? anim) && anim.CurrentFrame != null)
            {
                bmp = anim.CurrentFrame;
            }
            else
            {
                bmp = ResolveStaticBitmap(span.EmojiId);
            }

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

                // Keep crisp spacing between adjacent emojis inside each TextBox slot (zero overlap).
                double gap = 2.0;
                double maxW = r.Width > gap + 12.0 ? r.Width - gap : r.Width;
                double side = Math.Max(12.0, Math.Min(r.Height, maxW));
                double cx = origin.X + r.Left + r.Width * 0.5;
                double cy = origin.Y + r.Top + r.Height * 0.5;
                var drawRect = new Rect(cx - side * 0.5, cy - side * 0.5, side, side);
                double corner = Math.Round(side * 0.20, 1);

                slots.Add((maskRect, drawRect, corner, bmp, selected));
            }
        }

        if (slots.Count == 0)
        {
            return;
        }

        using (context.PushClip(clip))
        {
            // Pass 1: Cover underlying plain glyphs and paint continuous theme selection background.
            foreach (var slot in slots)
            {
                context.FillRectangle(maskBrush, slot.MaskRect);
                if (slot.Selected && selBrush != null)
                {
                    context.FillRectangle(selBrush, slot.MaskRect);
                }
            }

            // Pass 2: Draw custom emoji bitmaps (animated live frame or static fallback).
            foreach (var slot in slots)
            {
                using (context.PushClip(new RoundedRect(slot.DrawRect, slot.Corner)))
                {
                    context.DrawImage(slot.Bmp, new Rect(slot.Bmp.Size), slot.DrawRect);
                }
            }

            // Pass 3: Paint translucent theme selection color on top of selected slots.
            if (selBrush != null)
            {
                using (context.PushOpacity(selOverlayOpacity))
                {
                    foreach (var slot in slots)
                    {
                        if (!slot.Selected)
                        {
                            continue;
                        }

                        context.FillRectangle(selBrush, slot.MaskRect);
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

    private IBrush ResolveThemeSelectionBrush(TextBox textBox)
    {
        if (_presenter?.SelectionBrush != null)
        {
            return _presenter.SelectionBrush;
        }

        if (textBox.SelectionBrush != null)
        {
            return textBox.SelectionBrush;
        }

        if (this.TryFindResource("MessageTextSelectionBrush", ActualThemeVariant, out object? msgSel) && msgSel is IBrush msb)
        {
            return msb;
        }

        if (this.TryFindResource("MaterialPrimaryBrush", ActualThemeVariant, out object? res) && res is IBrush primary)
        {
            return primary;
        }

        return new SolidColorBrush(Color.FromRgb(144, 202, 255));
    }

    private static double ComputeOverlayOpacity(IBrush brush)
    {
        if (brush is ISolidColorBrush solid)
        {
            double effectiveAlpha = solid.Color.A * solid.Opacity;
            if (effectiveAlpha >= 180.0)
            {
                return 0.45;
            }

            if (effectiveAlpha > 1.0)
            {
                return Math.Clamp(115.0 / effectiveAlpha, 0.45, 0.85);
            }
        }

        return 0.45;
    }

    private static Bitmap? TryDecodeStatic(string path)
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

    private Bitmap? ResolveStaticBitmap(long emojiId)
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
                return TryDecodeStatic(path);
            }

            if (LoadingStaticIds.TryAdd(emojiId, 0))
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
                            LoadingStaticIds.TryRemove(emojiId, out byte _);
                            Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
                        }, TaskScheduler.Default);
                    }
                    else
                    {
                        LoadingStaticIds.TryRemove(emojiId, out byte _);
                    }
                }
                else
                {
                    LoadingStaticIds.TryRemove(emojiId, out byte _);
                }
            }
        }
        catch
        {
            LoadingStaticIds.TryRemove(emojiId, out byte _);
        }

        return null;
    }
}
