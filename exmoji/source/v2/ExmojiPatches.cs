using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using MandaGram.PluginSdk;
using FormattedText = MandaGram.PluginSdk.FormattedText;

namespace NeoPlugins.Exmoji;

/// <summary>
/// Shared state and helpers for exmoji v2.2.0 Harmony patches.
/// Fixes:
/// - Unique patchType per hook (PluginHost.HookSpec.Id == PatchType)
/// - Telegram-style emoji sizing (68/54/42/34/28/>=22 emoji-only, >=21 inline)
/// - Breathing margin between adjacent emojis (no sticking)
/// - Rounded corner clipping on WebM/video emoji backgrounds
/// - Smooth autoplay (AnimateEmoji=true + ExtendedWorkers instead of 2-thread limit + animated replies)
/// - Selection accent tint (MaterialPrimaryBrush ~32%) on selected inline emojis
/// - Reply custom emoji loading & sizing (18px)
/// - Composer live custom emoji overlay (no layout cycle!)
/// - Unlocked custom emoji picker with exmoji notice
/// </summary>
internal static class ExmojiRuntime
{
    private static readonly ConcurrentDictionary<long, bool> PremiumByUserId = new();
    private static long _lastSelfId;

    private static readonly ConcurrentDictionary<Type, FieldInfo?> SelfIdFieldCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> UserIdPropCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> UserPremiumPropCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> TextPropCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> TextBackingFieldCache = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo?> CloneMethodCache = new();

    [ThreadStatic]
    internal static bool InRichBody;
    [ThreadStatic]
    internal static bool CurrentIsEmojiOnly;
    [ThreadStatic]
    internal static int CurrentEmojiCount;

    private static readonly ConditionalWeakTable<Control, ExmojiComposerOverlay> Overlays = new();
    private static readonly ConditionalWeakTable<SelectableTextBlock, SelectionTracker> SelectionTrackers = new();
    private static readonly ConditionalWeakTable<Panel, Border> SelectionTintLayers = new();

    private static readonly int LineBreakLayoutLength = Environment.NewLine.Length;

    private sealed class SelectionTracker
    {
        private readonly SelectableTextBlock _block;

        internal SelectionTracker(SelectableTextBlock block)
        {
            _block = block;
            _block.PropertyChanged += OnPropertyChanged;
        }

        private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == SelectableTextBlock.SelectionStartProperty ||
                e.Property == SelectableTextBlock.SelectionEndProperty ||
                e.Property == SelectableTextBlock.SelectionBrushProperty)
            {
                ApplySelectionHighlight(_block);
            }
        }
    }

    internal static void AttachSelectionTracker(SelectableTextBlock block)
    {
        if (!SelectionTrackers.TryGetValue(block, out _))
        {
            SelectionTrackers.Add(block, new SelectionTracker(block));
        }

        ApplySelectionHighlight(block);
    }

    internal static void ApplySelectionHighlight(SelectableTextBlock block)
    {
        try
        {
            InlineCollection? inlines = block.Inlines;
            if (inlines == null || inlines.Count == 0)
            {
                return;
            }

            int selStart = Math.Min(block.SelectionStart, block.SelectionEnd);
            int selEnd = Math.Max(block.SelectionStart, block.SelectionEnd);
            bool hasSelection = selEnd > selStart;

            IBrush? rawSelBrush = hasSelection ? ResolveSelectionBrush(block) : null;
            double overlayOpacity = rawSelBrush != null ? ComputeSelectionOverlayOpacity(rawSelBrush) : 0.45;

            int pos = 0;
            foreach (Inline inline in inlines)
            {
                if (inline is Run run)
                {
                    pos += run.Text?.Length ?? 0;
                }
                else if (inline is LineBreak)
                {
                    pos += LineBreakLayoutLength;
                }
                else if (inline is InlineUIContainer container)
                {
                    bool selected = hasSelection && pos < selEnd && (pos + 1) > selStart;
                    if (container.Child is Panel outerPanel && SelectionTintLayers.TryGetValue(outerPanel, out Border? tint))
                    {
                        if (selected && rawSelBrush != null)
                        {
                            outerPanel.Background = rawSelBrush;
                            tint.Background = rawSelBrush;
                            tint.Opacity = overlayOpacity;
                            tint.IsVisible = true;
                        }
                        else
                        {
                            outerPanel.Background = null;
                            tint.IsVisible = false;
                        }
                    }

                    pos += 1;
                }
            }
        }
        catch { }
    }

    internal static void RegisterEmojiTintLayer(Panel outerPanel, int side, double corner)
    {
        if (SelectionTintLayers.TryGetValue(outerPanel, out _))
        {
            return;
        }

        var tint = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(corner),
            IsVisible = false,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        outerPanel.Children.Add(tint);
        SelectionTintLayers.Add(outerPanel, tint);
    }

    private static IBrush ResolveSelectionBrush(Control control)
    {
        if (control is SelectableTextBlock stb && stb.SelectionBrush != null)
        {
            return stb.SelectionBrush;
        }

        if (control.TryFindResource("MessageTextSelectionBrush", control.ActualThemeVariant, out object? msgSel) && msgSel is IBrush msb)
        {
            return msb;
        }

        if (control.TryFindResource("MaterialPrimaryBrush", control.ActualThemeVariant, out object? res) && res is IBrush primary)
        {
            return primary;
        }

        return new SolidColorBrush(Color.FromRgb(144, 202, 255));
    }

    private static double ComputeSelectionOverlayOpacity(IBrush brush)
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

    internal static bool IsSelfPremium(object? backend)
    {
        long selfId = ReadSelfId(backend);
        if (selfId <= 0)
        {
            selfId = Volatile.Read(ref _lastSelfId);
        }

        if (selfId > 0 && PremiumByUserId.TryGetValue(selfId, out bool premium))
        {
            return premium;
        }

        return false;
    }

    internal static bool IsAnyKnownSelfPremium()
    {
        long selfId = Volatile.Read(ref _lastSelfId);
        return selfId > 0 && PremiumByUserId.TryGetValue(selfId, out bool premium) && premium;
    }

    internal static void RecordUserPremium(object? user, bool forceAsSelf)
    {
        if (user == null)
        {
            return;
        }

        long id = ReadLongProp(user, "Id", UserIdPropCache);
        if (id <= 0)
        {
            return;
        }

        PropertyInfo? prop = UserPremiumPropCache.GetOrAdd(
            user.GetType(),
            static t => t.GetProperty("Premium", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        if (prop?.GetValue(user) is bool isPremium)
        {
            PremiumByUserId[id] = isPremium;
            if (forceAsSelf)
            {
                Volatile.Write(ref _lastSelfId, id);
            }
        }
    }

    internal static long ReadSelfId(object? backend)
    {
        if (backend == null)
        {
            return 0;
        }

        FieldInfo? field = SelfIdFieldCache.GetOrAdd(
            backend.GetType(),
            static t => t.GetField("_selfId", BindingFlags.Instance | BindingFlags.NonPublic));

        return field?.GetValue(backend) is long id ? id : 0;
    }

    internal static long ReadLongProp(object obj, string name, ConcurrentDictionary<Type, PropertyInfo?> cache)
    {
        PropertyInfo? prop = cache.GetOrAdd(
            obj.GetType(),
            t => t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        return prop?.GetValue(obj) is long value ? value : 0;
    }

    internal static void RewriteOutgoingText(object? backend, ref object recordObj)
    {
        if (recordObj == null)
        {
            return;
        }

        PropertyInfo? textProp = TextPropCache.GetOrAdd(
            recordObj.GetType(),
            static t => t.GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        if (textProp?.GetValue(recordObj) is not FormattedText current)
        {
            return;
        }

        bool isPremium = IsSelfPremium(backend);
        FormattedText transformed = ExmojiLogic.TransformForSend(current, isPremium);
        if (ReferenceEquals(transformed, current))
        {
            return;
        }

        Type type = recordObj.GetType();
        MethodInfo? cloneMethod = CloneMethodCache.GetOrAdd(
            type,
            static t => t.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        FieldInfo? backingField = TextBackingFieldCache.GetOrAdd(
            type,
            static t => t.GetField("<Text>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic));

        if (cloneMethod == null || backingField == null)
        {
            return;
        }

        object? copy = cloneMethod.Invoke(recordObj, null);
        if (copy == null)
        {
            return;
        }

        backingField.SetValue(copy, transformed);
        recordObj = copy;
    }

    internal static void ShowNonPremiumNotice(object picker)
    {
        FieldInfo? noticeField = picker.GetType().GetField("notice", BindingFlags.Instance | BindingFlags.NonPublic);
        if (noticeField?.GetValue(picker) is TextBlock notice)
        {
            notice.Text = ExmojiLogic.NonPremiumNoticeText;
            notice.IsVisible = true;
        }
    }

    internal static bool IsPickerPremium(object picker)
    {
        FieldInfo? knownField = picker.GetType().GetField("premiumKnown", BindingFlags.Instance | BindingFlags.NonPublic);
        FieldInfo? cachedField = picker.GetType().GetField("isPremiumCached", BindingFlags.Instance | BindingFlags.NonPublic);
        if (knownField?.GetValue(picker) is true && cachedField?.GetValue(picker) is bool p)
        {
            return p;
        }

        return IsAnyKnownSelfPremium();
    }

    internal static void TriggerReplyIconLoads(object bubble)
    {
        try
        {
            Type bt = bubble.GetType();
            object? replyIconsObj = bt.GetField("replyIcons", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(bubble);
            if (replyIconsObj is not IList replyIcons || replyIcons.Count == 0)
            {
                return;
            }

            object? view = bt.GetField("owner", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(bubble);
            object? current = bt.GetField("row", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(bubble);
            if (view == null || current == null)
            {
                return;
            }

            FieldInfo? workField = bt.GetField("emojiWork", BindingFlags.Instance | BindingFlags.NonPublic);
            CancellationTokenSource? cts = workField?.GetValue(bubble) as CancellationTokenSource;
            if (cts == null)
            {
                cts = new CancellationTokenSource();
                workField?.SetValue(bubble, cts);
            }

            MethodInfo? loadMethod = bt.GetMethod("LoadBubbleGlyphAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            if (loadMethod == null)
            {
                return;
            }

            bool isOutgoing = current.GetType().GetProperty("IsBubbleOutgoing", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(current) is true;
            string brushKey = isOutgoing ? "MaterialOnPrimaryContainerBrush" : "MaterialOnSurfaceBrush";

            foreach (object? slotObj in replyIcons)
            {
                if (slotObj is ValueTuple<long, Image, Control?, int> slot && slot.Item1 > 0 && slot.Item2.Source == null)
                {
                    _ = loadMethod.Invoke(bubble, new object?[]
                    {
                        view, current, slot.Item1, slot.Item2, slot.Item3, slot.Item4, brushKey, false, cts.Token, false
                    });
                }
            }
        }
        catch { }
    }

    internal static void SyncComposerOverlay(object composerView)
    {
        if (composerView is not Control viewControl)
        {
            return;
        }

        Type t = composerView.GetType();
        TextBox? input = t.GetField("Input", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(composerView) as TextBox;
        if (input == null)
        {
            return;
        }

        if (!Overlays.TryGetValue(viewControl, out ExmojiComposerOverlay? overlay))
        {
            if (input.Parent is not Panel parentPanel)
            {
                return;
            }

            overlay = new ExmojiComposerOverlay
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                ZIndex = 10,
            };

            if (parentPanel is Grid)
            {
                Grid.SetColumn(overlay, Grid.GetColumn(input));
                Grid.SetRow(overlay, Grid.GetRow(input));
                Grid.SetColumnSpan(overlay, Grid.GetColumnSpan(input));
                Grid.SetRowSpan(overlay, Grid.GetRowSpan(input));
            }

            parentPanel.Children.Add(overlay);
            overlay.Attach(input);
            Overlays.Add(viewControl, overlay);
        }

        object? session = t.GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(composerView);
        object? media = t.GetField("expressionMedia", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(composerView);
        object? targetNullable = t.GetProperty("target", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(composerView);
        if (session == null || targetNullable == null)
        {
            overlay.Update(null, null, null, new List<ExmojiComposerOverlay.EmojiSpan>());
            return;
        }

        object? draftsStore = session.GetType().GetProperty("Drafts", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(session);
        if (draftsStore == null)
        {
            return;
        }

        MethodInfo? readMethod = draftsStore.GetType().GetMethod("Read", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        object? draftView = readMethod?.Invoke(draftsStore, new object[] { targetNullable });
        object? snapshot = draftView?.GetType().GetProperty("Value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(draftView);
        object? draft = snapshot?.GetType().GetProperty("Draft", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(snapshot);
        if (draft == null)
        {
            overlay.Update(session, media, input.Text, new List<ExmojiComposerOverlay.EmojiSpan>());
            return;
        }

        string? draftText = draft.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(draft) as string;
        object? entitiesObj = draft.GetType().GetProperty("Entities", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(draft);

        var spans = new List<ExmojiComposerOverlay.EmojiSpan>();
        if (entitiesObj is IEnumerable entities)
        {
            foreach (object? entity in entities)
            {
                if (entity == null)
                {
                    continue;
                }

                Type et = entity.GetType();
                string? kind = et.GetProperty("Kind", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(entity) as string;
                if (kind != ExmojiLogic.CustomEmojiKind)
                {
                    continue;
                }

                int offset = et.GetProperty("Offset", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(entity) is int o ? o : -1;
                int length = et.GetProperty("Length", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(entity) is int l ? l : 0;
                object? payload = et.GetProperty("Payload", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(entity);
                if (payload is EntityPayload.Id id && id.Value > 0 && offset >= 0 && length > 0)
                {
                    spans.Add(new ExmojiComposerOverlay.EmojiSpan(offset, length, id.Value));
                }
            }
        }

        overlay.Update(session, media, draftText ?? input.Text, spans);
    }
}

public static class AcceptPatch
{
    public static void OnPostfix(object self)
    {
        try { ExmojiRuntime.RecordUserPremium(self, forceAsSelf: true); } catch { }
    }
}

public static class ProjectProfileUserPatch
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> IdCache = new();

    public static void OnPostfix(object __instance, object user)
    {
        try
        {
            long selfId = ExmojiRuntime.ReadSelfId(__instance);
            if (selfId > 0 && ExmojiRuntime.ReadLongProp(user, "Id", IdCache) == selfId)
            {
                ExmojiRuntime.RecordUserPremium(user, forceAsSelf: true);
            }
        }
        catch { }
    }
}

public static class SendAsyncPatch
{
    public static void OnPrefix(object __instance, ref object message)
    {
        try { ExmojiRuntime.RewriteOutgoingText(__instance, ref message); } catch { }
    }
}

public static class EditAsyncPatch
{
    public static void OnPrefix(object __instance, ref object edit)
    {
        try { ExmojiRuntime.RewriteOutgoingText(__instance, ref edit); } catch { }
    }
}

public static class SegmentsPatch
{
    public static void OnPrefix(ref FormattedText? text)
    {
        try
        {
            if (text == null) return;
            FormattedText transformed = ExmojiLogic.TransformForDisplay(text);
            if (!ReferenceEquals(transformed, text)) text = transformed;
        }
        catch { }
    }
}

public static class PrepareRichBodyPatch
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> HasBlocksProp = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> RichBodyProp = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> EmojiBodyField = new();

    public static void OnPrefix(object __instance, object current)
    {
        try
        {
            ExmojiRuntime.InRichBody = false;
            ExmojiRuntime.CurrentIsEmojiOnly = false;
            ExmojiRuntime.CurrentEmojiCount = 0;

            if (current == null) return;

            bool hasBlocks = HasBlocksProp.GetOrAdd(current.GetType(), static t => t.GetProperty("HasTextBlocks", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))?.GetValue(current) is true;
            if (hasBlocks) return;

            FormattedText? body = RichBodyProp.GetOrAdd(current.GetType(), static t => t.GetProperty("RichBody", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))?.GetValue(current) as FormattedText;
            var (isEmojiOnly, count) = ExmojiLogic.AnalyzeEmojiBody(body);

            ExmojiRuntime.InRichBody = true;
            ExmojiRuntime.CurrentIsEmojiOnly = isEmojiOnly;
            ExmojiRuntime.CurrentEmojiCount = count;

            SelectableTextBlock? emojiBody = EmojiBodyField.GetOrAdd(__instance.GetType(), static t => t.GetField("emojiBody", BindingFlags.Instance | BindingFlags.NonPublic))?.GetValue(__instance) as SelectableTextBlock;
            if (emojiBody != null)
            {
                double desiredLineHeight = isEmojiOnly ? double.NaN : Math.Round(emojiBody.FontSize * 1.32, 1);
                if (!desiredLineHeight.Equals(emojiBody.LineHeight) &&
                    !(double.IsNaN(desiredLineHeight) && double.IsNaN(emojiBody.LineHeight)))
                {
                    emojiBody.LineHeight = desiredLineHeight;
                }

                ExmojiRuntime.AttachSelectionTracker(emojiBody);
            }

            // Remove the chat bubble background for emoji-only messages (no text),
            // and restore normal bubble chrome when the recycled row displays text.
            if (__instance is Border bubble)
            {
                if (isEmojiOnly)
                {
                    bubble.SetValue(Border.BackgroundProperty, Brushes.Transparent);
                    bubble.SetValue(Border.BorderThicknessProperty, default(Thickness));
                    bubble.SetValue(Border.BoxShadowProperty, default(BoxShadows));
                }
                else
                {
                    bubble.ClearValue(Border.BackgroundProperty);
                    bubble.ClearValue(Border.BorderThicknessProperty);
                    bubble.ClearValue(Border.BoxShadowProperty);
                }
            }
        }
        catch { }
    }

    public static void OnPostfix()
    {
        ExmojiRuntime.InRichBody = false;
        ExmojiRuntime.CurrentIsEmojiOnly = false;
        ExmojiRuntime.CurrentEmojiCount = 0;
    }
}

public static class AddInlineEmojiPatch
{
    public static void OnPrefix(TextBlock text, ref int side)
    {
        try
        {
            if (ExmojiRuntime.InRichBody)
            {
                double fontSize = text?.FontSize ?? 14.5;
                int target = ExmojiLogic.ComputeEmojiSize(ExmojiRuntime.CurrentEmojiCount, ExmojiRuntime.CurrentIsEmojiOnly, fontSize);
                if (target > side || ExmojiRuntime.CurrentIsEmojiOnly)
                {
                    side = target;
                }
            }
            else if (side == 14)
            {
                // Bump tiny reply preview custom emojis to crisp 18px.
                side = 18;
            }
        }
        catch { }
    }

    public static void OnPostfix(TextBlock text, int side)
    {
        try
        {
            InlineCollection? inlines = text?.Inlines;
            if (inlines == null || inlines.Count == 0)
            {
                return;
            }

            if (inlines[^1] is InlineUIContainer container && container.Child is Panel outerPanel)
            {
                // Add crisp spacing so adjacent emojis never stick together.
                double padX = (ExmojiRuntime.InRichBody && ExmojiRuntime.CurrentIsEmojiOnly) ? 3.0 : 1.5;
                outerPanel.Margin = new Thickness(padX, 0.0, padX, 0.0);

                // Round harsh square edges on opaque black-background WebM meme emojis cleanly.
                double corner = Math.Round(side * 0.22, 1);
                outerPanel.Clip = new RectangleGeometry(new Rect(0, 0, side, side), corner, corner);

                // Add theme-accent selection tint overlay layer inside the container.
                ExmojiRuntime.RegisterEmojiTintLayer(outerPanel, side, corner);
            }
        }
        catch { }
    }
}

public static class UpdateReplyPatch
{
    public static void OnPostfix(object __instance)
    {
        ExmojiRuntime.TriggerReplyIconLoads(__instance);
    }
}

public static class AnimateEmojiPatch
{
    public static void OnPostfix(ref bool __result)
    {
        // Always autoplay animated TGS/WebM custom emojis smoothly.
        __result = true;
    }
}

public static class AnimationLimitsPatch
{
    // Flags from MandaGram.Core.AnimationLimit:
    // FrameWorkers = 0x100, InlineEmoji = 0x800, PreviewEmoji = 0x1000,
    // StaticPreviews = 0x4000, StaticReplies = 0x10000, StaticPicker = 0x20000,
    // StatusHover = 0x40000
    private const int UnlockMask = 0x100 | 0x800 | 0x1000 | 0x4000 | 0x10000 | 0x20000 | 0x40000;

    public static void OnPostfix(object limit, ref bool __result)
    {
        try
        {
            if (limit != null && (Convert.ToInt32(limit) & UnlockMask) != 0)
            {
                __result = false;
            }
        }
        catch { }
    }
}

public static class IsCustomEmojiFreeForPackPatch
{
    public static void OnPostfix(ref bool __result)
    {
        __result = true;
    }
}

public static class SetNoticePatch
{
    public static bool OnPrefix(object __instance, string? keyName)
    {
        try
        {
            if (keyName == "expressionPickerEntitlementUnknown")
            {
                ExmojiRuntime.ShowNonPremiumNotice(__instance);
                return false;
            }
        }
        catch { }
        return true;
    }
}

public static class UseEmojiPatch
{
    public static void OnPostfix(object __instance, long id)
    {
        try
        {
            if (id > 0 && !ExmojiRuntime.IsPickerPremium(__instance))
            {
                ExmojiRuntime.ShowNonPremiumNotice(__instance);
            }
        }
        catch { }
    }
}

public static class ComposerRenderPatch
{
    public static void OnPostfix(object __instance)
    {
        try { ExmojiRuntime.SyncComposerOverlay(__instance); } catch { }
    }
}

/// <summary>
/// Keeps CPU Skottie (.tgs) animations locked to real wall-clock time instead of
/// falling into 20x-50x slow-motion when tlottie.dll is absent on 4-core CPUs.
/// </summary>
internal static class LottieClockState
{
    internal static readonly ConditionalWeakTable<object, Stopwatch> Clocks = new();
    internal static FieldInfo? ElapsedField;
}

public static class LottieSourceReadPatch
{
    private static readonly TimeSpan MinCpuFrameDelay = TimeSpan.FromMilliseconds(33); // smooth 30 FPS

    public static void OnPrefix(object __instance)
    {
        try
        {
            LottieClockState.ElapsedField ??= __instance.GetType().GetField("elapsed", BindingFlags.Instance | BindingFlags.NonPublic);
            Stopwatch sw = LottieClockState.Clocks.GetValue(__instance, static _ => Stopwatch.StartNew());
            LottieClockState.ElapsedField?.SetValue(__instance, sw.Elapsed.TotalSeconds);
        }
        catch { }
    }

    public static void OnPostfix(ref TimeSpan delay)
    {
        try
        {
            // Prevent 60-120fps CPU Skottie from starving the 2-thread NativeDecodePool.
            if (delay > TimeSpan.Zero && delay < MinCpuFrameDelay)
            {
                delay = MinCpuFrameDelay;
            }
        }
        catch { }
    }
}

public static class LottieSourceRewindPatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            if (LottieClockState.Clocks.TryGetValue(__instance, out Stopwatch? sw))
            {
                sw.Restart();
            }
        }
        catch { }
    }
}
