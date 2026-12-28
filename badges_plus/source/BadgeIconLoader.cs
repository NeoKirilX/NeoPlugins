using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace NeoPlugins.BadgesPlus;

/// <summary>
/// Loads custom emoji badge icons (static PNG/WebP + live animated TGS/WebM/GIF)
/// using MandaGram's own CustomEmojiStore, SharedMotionHub, and ChatMediaFrames
/// — including native Telegram adaptive tinting (NeedsRepainting).
/// </summary>
internal static class BadgeIconLoader
{
    private static readonly ConcurrentDictionary<string, Bitmap> StaticCache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim BadgeWorkers = new(2, 2);
    private const int MaxStaticCache = 128;

    private static bool _hubResolved;
    private static PropertyInfo? _customEmojiProp;
    private static PropertyInfo? _stampProp;
    private static MethodInfo? _getCachedStaticMethod;
    private static MethodInfo? _getCachedStaticPathMethod;
    private static MethodInfo? _getAsyncMethod;
    private static MethodInfo? _isMotionMethod;
    private static MethodInfo? _presentAsyncMethod;
    private static MethodInfo? _subscribeMethod;
    private static Type? _leaseDelegateType;
    private static Type? _leaseType;
    private static PropertyInfo? _leaseValueProp;
    private static MethodInfo? _leaseRetireMethod;
    private static Type? _skColorType;
    private static ConstructorInfo? _skColorCtor;
    private static Type? _nullableSkColorType;
    private static ConstructorInfo? _nullableSkColorCtor;

    internal sealed class IconSubscription : IDisposable
    {
        internal readonly Image Target;
        internal readonly CancellationTokenSource Cts = new();
        internal IDisposable? CurrentLease;
        internal Bitmap? OwnedBitmap;
        internal bool Disposed;

        internal IconSubscription(Image target)
        {
            Target = target;
        }

        internal void SetOwnedBitmap(Bitmap bmp)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetOwnedBitmap(bmp), DispatcherPriority.Render);
                return;
            }

            if (Disposed || Cts.IsCancellationRequested || CurrentLease != null)
            {
                try { bmp.Dispose(); } catch { }
                return;
            }

            Bitmap? prev = OwnedBitmap;
            OwnedBitmap = bmp;
            Target.Source = bmp;
            Target.IsVisible = true;
            if (prev != null && !ReferenceEquals(prev, bmp))
            {
                try { prev.Dispose(); } catch { }
            }
        }

        internal void OnLease<TLease>(TLease lease) where TLease : class, IDisposable
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => OnLease(lease), DispatcherPriority.Render);
                return;
            }

            if (Disposed || Cts.IsCancellationRequested)
            {
                lease.Dispose();
                return;
            }

            Bitmap? bmp = null;
            try { bmp = _leaseValueProp?.GetValue(lease) as Bitmap; } catch { }
            if (bmp == null)
            {
                lease.Dispose();
                return;
            }

            IDisposable? prev = CurrentLease;
            CurrentLease = lease;
            Bitmap? oldOwned = OwnedBitmap;
            OwnedBitmap = null;
            Target.Source = bmp;
            Target.IsVisible = true;
            RetireLease(prev, Target);
            if (oldOwned != null)
            {
                try { oldOwned.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            try { Cts.Cancel(); } catch { }
            IDisposable? prev = CurrentLease;
            CurrentLease = null;
            Bitmap? oldOwned = OwnedBitmap;
            OwnedBitmap = null;
            RetireLease(prev, Target);
            if (oldOwned != null)
            {
                try { oldOwned.Dispose(); } catch { }
            }
            try { Cts.Dispose(); } catch { }
        }
    }

    private static void EnsureReflection()
    {
        if (_hubResolved) return;
        _hubResolved = true;
        try
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string? name = asm.GetName().Name;
                if (name == "MandaGram.Desktop")
                {
                    Type? framesType = asm.GetType("MandaGram.Desktop.Features.Conversation.ChatMediaFrames");
                    if (framesType != null)
                    {
                        _isMotionMethod = framesType.GetMethod("IsMotion", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, new[] { typeof(string) });
                        _presentAsyncMethod = framesType.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                            .FirstOrDefault(m => m.Name == "PresentAsync" && m.GetParameters().Length >= 12);
                        if (_presentAsyncMethod != null)
                        {
                            // param 11 is SKColor? tint (param 10 is Action<double>? position)
                            ParameterInfo tintParam = _presentAsyncMethod.GetParameters()[11];
                            _nullableSkColorType = tintParam.ParameterType;
                            _skColorType = Nullable.GetUnderlyingType(_nullableSkColorType);
                        }
                    }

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
                            if (_skColorType == null)
                            {
                                _nullableSkColorType = ps[3].ParameterType;
                                _skColorType = Nullable.GetUnderlyingType(_nullableSkColorType);
                            }
                        }
                    }
                }
            }

            if (_skColorType != null && _nullableSkColorType != null)
            {
                _skColorCtor = _skColorType.GetConstructor(new[] { typeof(byte), typeof(byte), typeof(byte), typeof(byte) });
                _nullableSkColorCtor = _nullableSkColorType.GetConstructor(new[] { _skColorType });
            }
        }
        catch (Exception ex)
        {
            BadgeStore.Log($"BadgeIconLoader.EnsureReflection error: {ex.GetType().Name}: {ex.Message}");
            _subscribeMethod = null;
        }
    }

    private static object? ResolveTintNullable(Control host, bool forceWhite)
    {
        EnsureReflection();
        if (_skColorCtor == null || _nullableSkColorCtor == null) return null;

        Color color = Colors.White;
        if (!forceWhite)
        {
            try
            {
                Control target = host;
                if (Application.Current != null && !target.IsAttachedToVisualTree())
                {
                    if (Application.Current.TryFindResource("MaterialPrimaryBrush", Application.Current.ActualThemeVariant, out object? appRes))
                    {
                        if (appRes is ISolidColorBrush ab) color = ab.Color;
                        else if (appRes is Color ac) color = ac;
                    }
                }
                else if (target.TryFindResource("MaterialPrimaryBrush", target.ActualThemeVariant, out object? res))
                {
                    if (res is ISolidColorBrush sb) color = sb.Color;
                    else if (res is Color c) color = c;
                }
            }
            catch { }
        }

        object skColor = _skColorCtor.Invoke(new object[] { color.R, color.G, color.B, color.A });
        return _nullableSkColorCtor.Invoke(new[] { skColor });
    }

    private static bool IsAttachedToVisualTree(this Control c) => c.Parent != null || TopLevel.GetTopLevel(c) != null;

    private static void RetireLease(IDisposable? lease, Visual? visual)
    {
        if (lease == null) return;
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

    private static Bitmap? TryDecodeStatic(string path)
    {
        if (StaticCache.TryGetValue(path, out Bitmap? cached)) return cached;
        if (StaticCache.Count >= MaxStaticCache) StaticCache.Clear();
        try
        {
            using var stream = File.OpenRead(path);
            Bitmap bmp = Bitmap.DecodeToWidth(stream, 48, BitmapInterpolationMode.HighQuality);
            StaticCache[path] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    internal static IconSubscription AttachBadge(object? session, Image img, long emojiId, int side, bool useWhiteTint = false, Control? tintHost = null)
    {
        var sub = new IconSubscription(img);
        if (session == null || emojiId <= 0) return sub;

        try
        {
            _customEmojiProp ??= session.GetType().GetProperty("CustomEmoji", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _stampProp ??= session.GetType().GetProperty("Stamp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object? store = _customEmojiProp?.GetValue(session);
            object? stamp = _stampProp?.GetValue(session);
            if (store == null || stamp == null) return sub;

            // Fast synchronous static preview only if it does NOT need adaptive repainting.
            bool needsRepaint = false;
            string? cachedPath = null;
            _getCachedStaticMethod ??= store.GetType().GetMethod("GetCachedStatic", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_getCachedStaticMethod != null)
            {
                object? tuple = _getCachedStaticMethod.Invoke(store, new object[] { emojiId });
                if (tuple != null)
                {
                    Type tt = tuple.GetType();
                    cachedPath = tt.GetField("Item1")?.GetValue(tuple) as string;
                    needsRepaint = tt.GetField("Item2")?.GetValue(tuple) is true;
                }
            }
            else
            {
                _getCachedStaticPathMethod ??= store.GetType().GetMethod("GetCachedStaticPath", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                cachedPath = _getCachedStaticPathMethod?.Invoke(store, new object[] { emojiId }) as string;
            }

            if (!needsRepaint && !string.IsNullOrEmpty(cachedPath) && File.Exists(cachedPath))
            {
                Bitmap? bmp = TryDecodeStatic(cachedPath);
                if (bmp != null)
                {
                    img.Source = bmp;
                    img.IsVisible = true;
                }
            }

            _ = LoadAndAnimateAsync(store, stamp, emojiId, side, useWhiteTint, tintHost ?? img, sub);
        }
        catch { }

        return sub;
    }

    private static async Task PresentStaticTintedAsync(string path, int side, object? tintNullable, IconSubscription sub)
    {
        if (_presentAsyncMethod == null) return;
        ParameterInfo[] ps = _presentAsyncMethod.GetParameters();
        object?[] args = new object?[ps.Length];
        // PresentAsync(path, side, scale, animate, loop, workers, publish, token, video, start, position, tint, speed, stream, streamLength, media, pooled, inlineBudget)
        Action<Bitmap> publish = bmp => sub.SetOwnedBitmap(bmp);
        args[0] = path;
        args[1] = Math.Max(16, Math.Min(48, side * 2));
        args[2] = 1.0;
        args[3] = false;
        args[4] = false;
        args[5] = BadgeWorkers;
        args[6] = publish;
        args[7] = sub.Cts.Token;
        if (ps.Length > 8) args[8] = false;
        if (ps.Length > 9) args[9] = 0.0;
        if (ps.Length > 10) args[10] = null;
        if (ps.Length > 11) args[11] = tintNullable;
        if (ps.Length > 12) args[12] = 1.0;
        for (int i = 13; i < ps.Length; i++)
        {
            args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
        }

        if (_presentAsyncMethod.Invoke(null, args) is Task task)
        {
            await task.ConfigureAwait(false);
        }
    }

    private static async Task LoadAndAnimateAsync(
        object store,
        object stamp,
        long emojiId,
        int side,
        bool useWhiteTint,
        Control tintHost,
        IconSubscription sub)
    {
        try
        {
            EnsureReflection();
            if (_getAsyncMethod == null)
            {
                _getAsyncMethod = store.GetType()
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "GetAsync" && m.GetParameters().Length == 3);
            }
            if (_getAsyncMethod == null) return;

            if (_getAsyncMethod.Invoke(store, new object[] { stamp, emojiId, sub.Cts.Token }) is not Task getTask) return;
            await getTask.ConfigureAwait(false);
            if (sub.Disposed || sub.Cts.IsCancellationRequested) return;

            object? resultObj = getTask.GetType().GetProperty("Result")?.GetValue(getTask);
            if (resultObj == null) return;

            Type rt = resultObj.GetType();
            string? originalPath = rt.GetField("Item1")?.GetValue(resultObj) as string;
            string? previewPath = rt.GetField("Item2")?.GetValue(resultObj) as string;
            bool needsRepainting = rt.GetField("Item3")?.GetValue(resultObj) is true;

            object? tintNullable = null;
            if (needsRepainting)
            {
                tintNullable = await Dispatcher.UIThread.InvokeAsync(() => ResolveTintNullable(tintHost, useWhiteTint));
                if (sub.Disposed || sub.Cts.IsCancellationRequested) return;
            }

            if (!string.IsNullOrEmpty(previewPath) && File.Exists(previewPath))
            {
                if (needsRepainting && _presentAsyncMethod != null)
                {
                    await PresentStaticTintedAsync(previewPath, side, tintNullable, sub).ConfigureAwait(false);
                }
                else
                {
                    Bitmap? bmp = TryDecodeStatic(previewPath);
                    if (bmp != null && !sub.Disposed)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!sub.Disposed && sub.CurrentLease == null)
                            {
                                sub.Target.Source = bmp;
                                sub.Target.IsVisible = true;
                            }
                        }, DispatcherPriority.Render);
                    }
                }
            }

            if (string.IsNullOrEmpty(originalPath) || !File.Exists(originalPath)) return;

            bool isMotion = _isMotionMethod != null && _isMotionMethod.Invoke(null, new object[] { originalPath }) is true;
            if (!isMotion || _subscribeMethod == null || _leaseDelegateType == null || _leaseType == null)
            {
                if (needsRepainting && _presentAsyncMethod != null)
                {
                    await PresentStaticTintedAsync(originalPath, side, tintNullable, sub).ConfigureAwait(false);
                }
                else
                {
                    Bitmap? bmp = TryDecodeStatic(originalPath);
                    if (bmp != null && !sub.Disposed)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!sub.Disposed && sub.CurrentLease == null)
                            {
                                sub.Target.Source = bmp;
                                sub.Target.IsVisible = true;
                            }
                        }, DispatcherPriority.Render);
                    }
                }
                return;
            }

            MethodInfo closedHandler = typeof(IconSubscription)
                .GetMethod(nameof(IconSubscription.OnLease), BindingFlags.Instance | BindingFlags.NonPublic)!
                .MakeGenericMethod(_leaseType);
            Delegate onFrame = Delegate.CreateDelegate(_leaseDelegateType, sub, closedHandler);

            object? subObj = _subscribeMethod.Invoke(null, new object?[]
            {
                originalPath,
                Math.Max(16, Math.Min(32, side * 2)),
                1.0,
                tintNullable,
                BadgeWorkers,
                null,
                onFrame,
                sub.Cts.Token
            });

            if (subObj is Task subTask)
            {
                await subTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            BadgeStore.Log($"BadgeIconLoader emoji={emojiId} error: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
