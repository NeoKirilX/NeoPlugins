using System.Globalization;
using System.Text;
using MandaGram.PluginSdk;

namespace NeoPlugins.Exmoji;

public static class ExmojiLogic
{
    public const string CustomEmojiKind = "custom_emoji";
    public const string TextUrlKind = "text_url";
    public const string DefaultFallbackEmoji = "\U0001F31F"; // 🌟
    private const string TgEmojiPrefix = "tg://emoji?id=";

    private readonly record struct Replacement(
        int Start,
        int End,
        string EmojiText,
        long EmojiId);

    /// <summary>
    /// Parses a positive 64-bit custom emoji document ID from a tg://emoji?id=... URL.
    /// </summary>
    public static bool TryParseEmojiId(string? url, out long emojiId)
    {
        emojiId = 0;
        if (string.IsNullOrEmpty(url))
        {
            return false;
        }

        int idx = url.IndexOf("tg://emoji?id=", StringComparison.OrdinalIgnoreCase);
        int start;
        if (idx >= 0)
        {
            start = idx + TgEmojiPrefix.Length;
        }
        else
        {
            return false;
        }

        int end = start;
        while (end < url.Length && url[end] >= '0' && url[end] <= '9')
        {
            end++;
        }

        if (end == start)
        {
            return false;
        }

        return long.TryParse(url.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out emojiId)
               && emojiId > 0;
    }

    /// <summary>
    /// Transforms any link-encoded custom emojis (text_url, [e](tg://emoji?id=...), e(tg://emoji?id=...),
    /// or bare tg://emoji?id=...) into native custom_emoji entities for display in RichText.
    /// Returns the original reference if nothing changed.
    /// </summary>
    public static FormattedText TransformForDisplay(FormattedText input)
    {
        return Transform(input, asCustomEmoji: true, out bool changed) is var result && changed ? result : input;
    }

    /// <summary>
    /// Transforms outgoing message text based on whether the active account has Telegram Premium:
    /// - Premium: emits native custom_emoji entities (standard Telegram Premium emoji).
    /// - Non-Premium: emits clean text_url entities pointing to tg://emoji?id=ID (renders as clean
    ///   normal emoji on clients without exmoji and as full custom emoji on clients with exmoji).
    /// </summary>
    public static FormattedText TransformForSend(FormattedText input, bool isPremium)
    {
        return Transform(input, asCustomEmoji: isPremium, out bool changed) is var result && changed ? result : input;
    }

    private static FormattedText Transform(FormattedText input, bool asCustomEmoji, out bool changed)
    {
        changed = false;
        string raw = input.Text ?? "";
        IReadOnlyList<MessageEntity> srcEntities = input.Entities ?? Array.Empty<MessageEntity>();

        // Step 1: Rewrite text-based tg://emoji?id=... patterns into clean emoji + target entities.
        List<Replacement> replacements = FindTextReplacements(raw);
        if (replacements.Count == 0)
        {
            // Fast path: check if any existing entity needs conversion.
            List<MessageEntity>? updated = null;
            for (int i = 0; i < srcEntities.Count; i++)
            {
                MessageEntity e = srcEntities[i];
                if (TryConvertEntity(e, asCustomEmoji, out MessageEntity converted))
                {
                    updated ??= new List<MessageEntity>(srcEntities);
                    updated[i] = converted;
                    changed = true;
                }
            }

            return changed ? new FormattedText(raw, updated!) : input;
        }

        // Rebuild text while recording offset map deltas.
        var sb = new StringBuilder(raw.Length);
        var newEntities = new List<MessageEntity>(srcEntities.Count + replacements.Count);
        int cursor = 0;

        foreach (Replacement r in replacements)
        {
            if (r.Start > cursor)
            {
                sb.Append(raw, cursor, r.Start - cursor);
            }

            int newOffset = sb.Length;
            sb.Append(r.EmojiText);
            int newLength = r.EmojiText.Length;

            newEntities.Add(MakeEmojiEntity(newOffset, newLength, r.EmojiId, asCustomEmoji));
            cursor = r.End;
        }

        if (cursor < raw.Length)
        {
            sb.Append(raw, cursor, raw.Length - cursor);
        }

        // Shift and carry over non-conflicting existing entities.
        foreach (MessageEntity e in srcEntities)
        {
            if (e.Offset < 0 || e.Length <= 0 || e.Offset > raw.Length - e.Length)
            {
                continue;
            }

            int oldStart = e.Offset;
            int oldEnd = e.Offset + e.Length;

            // Drop text_url / url / custom_emoji entities that sat directly inside a replaced tg://emoji?id=... span.
            bool coveredByReplacement = false;
            foreach (Replacement r in replacements)
            {
                if (oldStart >= r.Start && oldEnd <= r.End &&
                    (e.Kind == TextUrlKind || e.Kind == "url" || e.Kind == CustomEmojiKind))
                {
                    coveredByReplacement = true;
                    break;
                }
            }

            if (coveredByReplacement)
            {
                continue;
            }

            int mappedStart = MapOffset(oldStart, replacements, isEnd: false);
            int mappedEnd = MapOffset(oldEnd, replacements, isEnd: true);
            int mappedLen = mappedEnd - mappedStart;
            if (mappedLen <= 0)
            {
                continue;
            }

            var shifted = e with { Offset = mappedStart, Length = mappedLen };
            if (TryConvertEntity(shifted, asCustomEmoji, out MessageEntity converted))
            {
                newEntities.Add(converted);
            }
            else
            {
                newEntities.Add(shifted);
            }
        }

        // Keep entities deterministically ordered by offset, then descending length.
        newEntities.Sort((a, b) =>
        {
            int cmp = a.Offset.CompareTo(b.Offset);
            return cmp != 0 ? cmp : b.Length.CompareTo(a.Length);
        });

        changed = true;
        return new FormattedText(sb.ToString(), newEntities);
    }

    private static bool TryConvertEntity(MessageEntity entity, bool asCustomEmoji, out MessageEntity converted)
    {
        if (asCustomEmoji && entity.Kind == TextUrlKind && entity.Payload is EntityPayload.Text textPayload &&
            TryParseEmojiId(textPayload.Value, out long idFromUrl))
        {
            converted = new MessageEntity(entity.Offset, entity.Length, CustomEmojiKind, new EntityPayload.Id(idFromUrl));
            return true;
        }

        if (!asCustomEmoji && entity.Kind == CustomEmojiKind && entity.Payload is EntityPayload.Id idPayload &&
            idPayload.Value > 0)
        {
            converted = new MessageEntity(entity.Offset, entity.Length, TextUrlKind, new EntityPayload.Text($"{TgEmojiPrefix}{idPayload.Value}"));
            return true;
        }

        converted = entity;
        return false;
    }

    private static MessageEntity MakeEmojiEntity(int offset, int length, long emojiId, bool asCustomEmoji)
    {
        return asCustomEmoji
            ? new MessageEntity(offset, length, CustomEmojiKind, new EntityPayload.Id(emojiId))
            : new MessageEntity(offset, length, TextUrlKind, new EntityPayload.Text($"{TgEmojiPrefix}{emojiId}"));
    }

    private static List<Replacement> FindTextReplacements(string raw)
    {
        var list = new List<Replacement>();
        if (raw.IndexOf(TgEmojiPrefix, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return list;
        }

        int pos = 0;
        int lastEnd = 0;

        while (pos < raw.Length)
        {
            int urlIdx = raw.IndexOf(TgEmojiPrefix, pos, StringComparison.OrdinalIgnoreCase);
            if (urlIdx < 0)
            {
                break;
            }

            int idStart = urlIdx + TgEmojiPrefix.Length;
            int idEnd = idStart;
            while (idEnd < raw.Length && raw[idEnd] >= '0' && raw[idEnd] <= '9')
            {
                idEnd++;
            }

            if (idEnd == idStart ||
                !long.TryParse(raw.AsSpan(idStart, idEnd - idStart), NumberStyles.None, CultureInfo.InvariantCulture, out long emojiId) ||
                emojiId <= 0)
            {
                pos = idStart;
                continue;
            }

            bool hasOpenParen = urlIdx > lastEnd && raw[urlIdx - 1] == '(';
            int urlEnd = idEnd;
            bool hasCloseParen = hasOpenParen && urlEnd < raw.Length && raw[urlEnd] == ')';
            if (hasCloseParen)
            {
                urlEnd++;
            }

            int patternStart = (hasOpenParen && hasCloseParen) ? urlIdx - 1 : urlIdx;
            bool isMarkdown = false;
            int start = patternStart;
            string emoji = DefaultFallbackEmoji;

            // Format 1: [emoji](tg://emoji?id=12345)
            if (hasOpenParen && hasCloseParen && patternStart > lastEnd && raw[patternStart - 1] == ']')
            {
                int bracketStart = raw.LastIndexOf('[', patternStart - 2);
                if (bracketStart >= lastEnd)
                {
                    string inside = raw.Substring(bracketStart + 1, patternStart - 1 - (bracketStart + 1));
                    if (inside.Length > 0 && inside.Length <= 32 && !inside.Contains('\n'))
                    {
                        isMarkdown = true;
                        start = bracketStart;
                        emoji = inside;
                    }
                }
            }

            // Format 2: emoji(tg://emoji?id=12345) or emoji tg://emoji?id=12345
            if (!isMarkdown)
            {
                if (TryExtractPrecedingEmoji(raw, lastEnd, patternStart, out int emojiStart, out string found))
                {
                    start = emojiStart;
                    emoji = found;
                }
            }

            list.Add(new Replacement(start, urlEnd, emoji, emojiId));
            lastEnd = urlEnd;
            pos = urlEnd;
        }

        return list;
    }

    private static bool TryExtractPrecedingEmoji(string raw, int minStart, int endPos, out int emojiStart, out string emojiText)
    {
        emojiStart = endPos;
        emojiText = DefaultFallbackEmoji;
        if (endPos <= minStart)
        {
            return false;
        }

        string slice = raw.Substring(minStart, endPos - minStart);
        int[] indices = StringInfo.ParseCombiningCharacters(slice);
        if (indices.Length == 0)
        {
            return false;
        }

        int lastIdx = indices[^1];
        string cluster = slice.Substring(lastIdx);
        if (IsEmojiCluster(cluster))
        {
            emojiStart = minStart + lastIdx;
            emojiText = cluster;
            return true;
        }

        return false;
    }

    private static bool IsEmojiCluster(string cluster)
    {
        if (string.IsNullOrEmpty(cluster))
        {
            return false;
        }

        // Reject plain ASCII letters/digits/whitespace/punctuation.
        if (cluster.Length == 1)
        {
            char c = cluster[0];
            if (c < 0x2000)
            {
                return false;
            }
            // Common BMP symbols/emojis (e.g. ⚡ U+26A1, ✨ U+2728, ⭐ U+2B50, ❤ U+2764, ✅ U+2705)
            return c is >= '\u203C' and <= '\u3299';
        }

        foreach (Rune rune in cluster.EnumerateRunes())
        {
            int v = rune.Value;
            if (v >= 0x1F000 || (v >= 0x203C && v <= 0x3299) || v == 0xFE0F || v == 0x200D)
            {
                return true;
            }
        }

        return false;
    }

    private static int MapOffset(int oldOffset, List<Replacement> replacements, bool isEnd)
    {
        int delta = 0;
        foreach (Replacement r in replacements)
        {
            if (oldOffset <= r.Start)
            {
                return oldOffset + delta;
            }

            if (oldOffset >= r.End)
            {
                delta += r.EmojiText.Length - (r.End - r.Start);
                continue;
            }

            // Inside a replaced span: clamp start to emoji start, end to emoji end.
            int mappedStart = r.Start + delta;
            return isEnd ? mappedStart + r.EmojiText.Length : mappedStart;
        }

        return oldOffset + delta;
    }
}
