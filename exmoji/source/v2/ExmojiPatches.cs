using System.Collections.Concurrent;
using System.Reflection;
using MandaGram.PluginSdk;

namespace NeoPlugins.Exmoji;

/// <summary>
/// Harmony hooks loaded by MandaGram 0.4.0-dev PluginHost (trusted-dotnet mode).
/// Zero compile-time coupling to internal MandaGram.Core / MandaGram.Desktop types.
/// </summary>
public static class ExmojiPatches
{
    private static readonly ConcurrentDictionary<long, bool> PremiumByUserId = new();
    private static long _lastSelfId;

    private static readonly ConcurrentDictionary<Type, FieldInfo?> SelfIdFieldCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> UserIdPropCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> UserPremiumPropCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> TextPropCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> TextBackingFieldCache = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo?> CloneMethodCache = new();

    /// <summary>
    /// Postfix on MandaGram.Core.GrapeTelegramBackend.Accept(TelegramClient, User).
    /// Captures the active account's Premium flag synchronously on login/resume.
    /// </summary>
    public static void OnAcceptPostfix(object self)
    {
        try
        {
            RecordUserPremium(self, forceAsSelf: true);
        }
        catch
        {
            // Never disrupt client login.
        }
    }

    /// <summary>
    /// Postfix on MandaGram.Core.GrapeTelegramBackend.ProjectProfileUser(User).
    /// Keeps the cached Premium flag fresh whenever Telegram sends an updated self User object.
    /// </summary>
    public static void OnProjectProfileUserPostfix(object __instance, object user)
    {
        try
        {
            long selfId = ReadSelfId(__instance);
            if (selfId > 0)
            {
                long userId = ReadLongProp(user, "Id", UserIdPropCache);
                if (userId == selfId)
                {
                    RecordUserPremium(user, forceAsSelf: true);
                }
            }
        }
        catch
        {
            // Silent fail-safe.
        }
    }

    /// <summary>
    /// Prefix on MandaGram.Core.GrapeTelegramBackend.SendAsync(ConversationKey, OutgoingMessage, CancellationToken, MediaSendAdmission?).
    /// - Premium account: converts any tg://emoji?id=... into native custom_emoji.
    /// - Non-Premium account: converts any custom_emoji or raw link into clean text_url(tg://emoji?id=...).
    /// </summary>
    public static void OnSendAsyncPrefix(object __instance, ref object message)
    {
        try
        {
            if (message == null)
            {
                return;
            }

            FormattedText? current = ReadFormattedText(message);
            if (current == null)
            {
                return;
            }

            bool isPremium = IsSelfPremium(__instance);
            FormattedText transformed = ExmojiLogic.TransformForSend(current, isPremium);
            if (!ReferenceEquals(transformed, current))
            {
                object? cloned = CloneWithText(message, transformed);
                if (cloned != null)
                {
                    message = cloned;
                }
            }
        }
        catch
        {
            // Never break message sending.
        }
    }

    /// <summary>
    /// Prefix on MandaGram.Core.GrapeTelegramBackend.EditAsync(ConversationKey, OutgoingEdit, CancellationToken).
    /// Applies the same Premium-aware transformation when editing messages or captions.
    /// </summary>
    public static void OnEditAsyncPrefix(object __instance, ref object edit)
    {
        try
        {
            if (edit == null)
            {
                return;
            }

            FormattedText? current = ReadFormattedText(edit);
            if (current == null)
            {
                return;
            }

            bool isPremium = IsSelfPremium(__instance);
            FormattedText transformed = ExmojiLogic.TransformForSend(current, isPremium);
            if (!ReferenceEquals(transformed, current))
            {
                object? cloned = CloneWithText(edit, transformed);
                if (cloned != null)
                {
                    edit = cloned;
                }
            }
        }
        catch
        {
            // Never break message editing.
        }
    }

    /// <summary>
    /// Prefix on MandaGram.Desktop.DesignSystem.Controls.RichText.Segments(FormattedText?, ISet&lt;int&gt;, out List&lt;RichSpan&gt;, bool, bool).
    /// Turns all tg://emoji?id=... links/text into real custom_emoji entities so MandaGram renders
    /// them identically to native animated/static Telegram Premium emojis everywhere in the UI.
    /// </summary>
    public static void OnSegmentsPrefix(ref FormattedText? text)
    {
        try
        {
            if (text == null)
            {
                return;
            }

            FormattedText transformed = ExmojiLogic.TransformForDisplay(text);
            if (!ReferenceEquals(transformed, text))
            {
                text = transformed;
            }
        }
        catch
        {
            // Never crash UI text layout.
        }
    }

    private static bool IsSelfPremium(object? backend)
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

        // Conservative fallback when status is not yet cached: encode as link so emoji ID is never lost.
        return false;
    }

    private static void RecordUserPremium(object? user, bool forceAsSelf)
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

        PropertyInfo? premiumProp = UserPremiumPropCache.GetOrAdd(
            user.GetType(),
            static t => t.GetProperty("Premium", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        if (premiumProp?.GetValue(user) is bool isPremium)
        {
            PremiumByUserId[id] = isPremium;
            if (forceAsSelf)
            {
                Volatile.Write(ref _lastSelfId, id);
            }
        }
    }

    private static long ReadSelfId(object? backend)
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

    private static long ReadLongProp(object obj, string name, ConcurrentDictionary<Type, PropertyInfo?> cache)
    {
        PropertyInfo? prop = cache.GetOrAdd(
            obj.GetType(),
            t => t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        return prop?.GetValue(obj) is long value ? value : 0;
    }

    private static FormattedText? ReadFormattedText(object recordObj)
    {
        PropertyInfo? prop = TextPropCache.GetOrAdd(
            recordObj.GetType(),
            static t => t.GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        return prop?.GetValue(recordObj) as FormattedText;
    }

    private static object? CloneWithText(object recordObj, FormattedText newText)
    {
        Type type = recordObj.GetType();
        MethodInfo? cloneMethod = CloneMethodCache.GetOrAdd(
            type,
            static t => t.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        FieldInfo? backingField = TextBackingFieldCache.GetOrAdd(
            type,
            static t => t.GetField("<Text>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic));

        if (cloneMethod == null || backingField == null)
        {
            return null;
        }

        object? copy = cloneMethod.Invoke(recordObj, null);
        if (copy == null)
        {
            return null;
        }

        backingField.SetValue(copy, newText);
        return copy;
    }
}
