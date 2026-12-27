using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MandaGram.PluginSdk;

namespace NeoPlugins.Exmoji;

/// <summary>
/// Shared state and helpers for exmoji v2.1.0 Harmony patches.
/// Note: MandaGram.PluginHost.Trusted.HookSpec uses PatchType as its unique ID,
/// so each hook in manifest.json points to its own tiny patch class below.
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

    // Thread-local context set during ConversationPhotoBubble.PrepareRichBody
    [ThreadStatic]
    internal static bool InRichBody;
    [ThreadStatic]
    internal static bool CurrentIsEmojiOnly;
    [ThreadStatic]
    internal static int CurrentEmojiCount;

    private static readonly ConditionalWeakTable<Control, ExmojiComposerOverlay> Overlays = new();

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
        object? targetNullable = t.GetProperty("target", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(composerView);
        if (session == null || targetNullable == null)
        {
            overlay.Update(null, null, new List<ExmojiComposerOverlay.EmojiSpan>());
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
            overlay.Update(session, input.Text, new List<ExmojiComposerOverlay.EmojiSpan>());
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

        overlay.Update(session, draftText ?? input.Text, spans);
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
    public static void OnPostfix(object __instance, object user)
    {
        try
        {
            long selfId = ExmojiRuntime.ReadSelfId(__instance);
            if (selfId > 0 && ExmojiRuntime.ReadLongProp(user, "Id", new ConcurrentDictionary<Type, PropertyInfo?>()) == selfId)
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

            // Ensure giant 1-3 emoji-only messages aren't vertically clipped by fixed LineHeight.
            SelectableTextBlock? emojiBody = EmojiBodyField.GetOrAdd(__instance.GetType(), static t => t.GetField("emojiBody", BindingFlags.Instance | BindingFlags.NonPublic))?.GetValue(__instance) as SelectableTextBlock;
            if (emojiBody != null)
            {
                if (isEmojiOnly)
                {
                    emojiBody.LineHeight = double.NaN;
                }
                else
                {
                    emojiBody.LineHeight = Math.Round(emojiBody.FontSize * 1.32, 1);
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
            if (!ExmojiRuntime.InRichBody)
            {
                return;
            }

            double fontSize = text?.FontSize ?? 14.5;
            int target = ExmojiLogic.ComputeEmojiSize(ExmojiRuntime.CurrentEmojiCount, ExmojiRuntime.CurrentIsEmojiOnly, fontSize);
            if (target > side || ExmojiRuntime.CurrentIsEmojiOnly)
            {
                side = target;
            }
        }
        catch { }
    }
}

public static class IsCustomEmojiFreeForPackPatch
{
    public static void OnPostfix(ref bool __result)
    {
        // When exmoji is active, all custom emoji packs are unlocked.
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
