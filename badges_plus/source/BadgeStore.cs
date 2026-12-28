using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NeoPlugins.BadgesPlus;

/// <summary>
/// Fetches, caches, and merges ALL badge sources unconditionally (no settings needed):
/// - Opexgram (primary only, no mirror): https://badges.mk69.dev/v1/badges
/// - exteraGram (with AyuGram desktop2 fallback mirror): https://api.exteragram.app/api/v1/profiles/compact
/// - exDesktop: https://raw.githubusercontent.com/metawka/exDesktop/main/badges.json
/// - VibeGram: https://api-vibegram.vercel.app/
/// - AstraGram: https://badge.astragram.dpdns.org/v1/badges
/// - pixelGram: https://raw.githubusercontent.com/JettaXP/pixelGram/main/Banners/badges.tsv
/// - VisualGram: https://raw.githubusercontent.com/VisualGram/VisualGramDesktop/main/supporters.json
/// - Cherrygram (hardcoded official IDs from public Constants.kt / BadgeHelper.kt)
/// </summary>
public static class BadgeStore
{
    public const string OpexUrl = "https://badges.mk69.dev/v1/badges";
    public const string ExteraUrl = "https://api.exteragram.app/api/v1/profiles/compact";
    public const string AyuGramFallbackUrl = "https://update.ayugram.one/rc/current/desktop2";
    public const string ExDesktopUrl = "https://raw.githubusercontent.com/metawka/exDesktop/main/badges.json";
    public const string VibeGramUrl = "https://api-vibegram.vercel.app/";
    public const string AstraGramUrl = "https://badge.astragram.dpdns.org/v1/badges";
    public const string PixelGramUrl = "https://raw.githubusercontent.com/JettaXP/pixelGram/main/Banners/badges.tsv";
    public const string VisualGramUrl = "https://raw.githubusercontent.com/VisualGram/VisualGramDesktop/main/supporters.json";

    public const long DefaultOpexDocId = 5846172856110555496L;
    public const long DefaultExteraSupporterDocId = 5391059537102927631L;
    public const long DefaultExteraDeveloperDocId = 5359407509327085568L;
    public const long DefaultExDesktopDocId = 5194998622252477838L;
    public const long DefaultExDesktopDevDocId = 5195201666831396473L;

    // First adaptive emoji (text_color=True, video/webm) from https://t.me/addemoji/VibeGram_Adaptive
    public const long DefaultVibeGramDocId = 4907065204434536253L;

    // Public Cherrygram emoji IDs from arsLan4k1390/Cherrygram Constants.kt
    public const long CherryEmojiLogoDocId = 5220045200780458122L;
    public const long CherryEmojiVerifiedDocId = 5449476181864779205L;
    public const long CherryEmojiVerifiedBraDocId = 5451850156318181341L;
    public const long CherryEmojiDonateDocId = 5411229175971322671L;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8),
    };

    private static readonly object StartGate = new();
    private static readonly object LogGate = new();
    private static bool _started;
    private static CancellationTokenSource? _cts;

    private static volatile Dictionary<long, List<BadgeInfo>> _opex = new();
    private static volatile Dictionary<long, List<BadgeInfo>> _extera = new();
    private static volatile Dictionary<long, List<BadgeInfo>> _exDesktop = new();
    private static volatile Dictionary<long, List<BadgeInfo>> _vibe = new();
    private static volatile Dictionary<long, List<BadgeInfo>> _astra = new();
    private static volatile Dictionary<long, List<BadgeInfo>> _pixel = new();
    private static volatile Dictionary<long, List<BadgeInfo>> _visual = new();
    private static readonly Dictionary<long, List<BadgeInfo>> _cherry = BuildCherrygramHardcoded();
    private static readonly ConcurrentDictionary<long, string> Names = new();

    private static Dictionary<long, List<BadgeInfo>> BuildCherrygramHardcoded()
    {
        var map = new Dictionary<long, List<BadgeInfo>>();
        // Official IDs from arsLan4k1390/Cherrygram Constants.kt & BadgeHelper.kt
        AddBadge(map, new BadgeInfo(
            282287840L,
            CherryEmojiVerifiedBraDocId,
            "{name} — владелец и разработчик Cherrygram",
            BadgeSource.Cherrygram,
            Role: "owner",
            Flags: 1,
            Title: "Cherrygram Owner"));
        AddBadge(map, new BadgeInfo(
            1776033848L,
            CherryEmojiVerifiedDocId,
            "Официальный канал Cherrygram (@cherrygram)",
            BadgeSource.Cherrygram,
            Role: "official",
            Flags: 1,
            Title: "Cherrygram Official"));
        AddBadge(map, new BadgeInfo(
            1554776538L,
            CherryEmojiVerifiedDocId,
            "Официальный чат поддержки Cherrygram (@CherrygramSupport)",
            BadgeSource.Cherrygram,
            Role: "official",
            Flags: 1,
            Title: "Cherrygram Support"));
        AddBadge(map, new BadgeInfo(
            1557718915L,
            CherryEmojiVerifiedDocId,
            "Официальный канал Cherrygram APKs (@CherrygramAPKs)",
            BadgeSource.Cherrygram,
            Role: "official",
            Flags: 1,
            Title: "Cherrygram APKs"));
        AddBadge(map, new BadgeInfo(
            1544768810L,
            CherryEmojiVerifiedDocId,
            "Официальный канал Cherrygram Beta APKs (@CherrygramBetaAPKs)",
            BadgeSource.Cherrygram,
            Role: "official",
            Flags: 1,
            Title: "Cherrygram Beta"));
        AddBadge(map, new BadgeInfo(
            1719103382L,
            CherryEmojiVerifiedDocId,
            "Официальный архив Cherrygram",
            BadgeSource.Cherrygram,
            Role: "official",
            Flags: 1,
            Title: "Cherrygram Archive"));
        return map;
    }

    private static string CacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MandaGram", "data", "plugins", "badges_plus");

    static BadgeStore()
    {
        try
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("MandaGram/0.4 BadgesPlus/0.1.0");
            Http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        }
        catch { }
    }

    internal static void Log(string msg)
    {
        try
        {
            lock (LogGate)
            {
                Directory.CreateDirectory(CacheDir);
                string path = Path.Combine(CacheDir, "debug.log");
                if (File.Exists(path) && new FileInfo(path).Length > 32768)
                {
                    File.WriteAllText(path, "", Utf8NoBom);
                }
                File.AppendAllText(path, $"{DateTime.UtcNow:HH:mm:ss.fff} {msg}\n", Utf8NoBom);
            }
        }
        catch { }
    }

    public static void EnsureStarted()
    {
        if (_started) return;
        lock (StartGate)
        {
            if (_started) return;
            _started = true;
            Log("BadgesPlus v0.1.0 starting...");
            LoadAllFromCache();
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _ = Task.Run(() => SyncLoopAsync(token), token);
        }
    }

    public static void RecordName(long id, string? name)
    {
        if (id == 0 || string.IsNullOrWhiteSpace(name)) return;
        Names[id] = name.Trim();
    }

    public static string GetName(long id, string? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(fallback)) return fallback.Trim();
        if (id != 0 && Names.TryGetValue(id, out string? cached) && !string.IsNullOrEmpty(cached))
        {
            return cached;
        }
        return "Пользователь";
    }

    /// <summary>
    /// Returns ALL unique badges for a user or chat/channel ID across Opexgram + exteraGram + exDesktop.
    /// Handles Telegram -100... supergroup/channel IDs as well as raw positive/negative IDs.
    /// </summary>
    public static List<BadgeInfo> GetAllBadges(long id)
    {
        if (id == 0) return EmptyList;

        var candidates = new List<long>(3) { id };
        if (id < -1_000_000_000_000L)
        {
            long raw = -id - 1_000_000_000_000L;
            candidates.Add(raw);
            candidates.Add(-raw);
        }
        else if (id < 0)
        {
            candidates.Add(-1_000_000_000_000L + id);
        }

        List<BadgeInfo>? result = null;
        HashSet<string>? seenKeys = null;

        foreach (long key in candidates)
        {
            if (_opex.TryGetValue(key, out List<BadgeInfo>? op))
            {
                result ??= new List<BadgeInfo>(op.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, op);
            }

            if (_extera.TryGetValue(key, out List<BadgeInfo>? ex))
            {
                result ??= new List<BadgeInfo>(ex.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, ex);
            }

            if (_exDesktop.TryGetValue(key, out List<BadgeInfo>? xd))
            {
                result ??= new List<BadgeInfo>(xd.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, xd);
            }

            if (_vibe.TryGetValue(key, out List<BadgeInfo>? vg))
            {
                result ??= new List<BadgeInfo>(vg.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, vg);
            }

            if (_astra.TryGetValue(key, out List<BadgeInfo>? ag))
            {
                result ??= new List<BadgeInfo>(ag.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, ag);
            }

            if (_pixel.TryGetValue(key, out List<BadgeInfo>? pg))
            {
                result ??= new List<BadgeInfo>(pg.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, pg);
            }

            if (_visual.TryGetValue(key, out List<BadgeInfo>? vis))
            {
                result ??= new List<BadgeInfo>(vis.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, vis);
            }

            if (_cherry.TryGetValue(key, out List<BadgeInfo>? cg))
            {
                result ??= new List<BadgeInfo>(cg.Count);
                seenKeys ??= new HashSet<string>(StringComparer.Ordinal);
                AddUnique(result, seenKeys, cg);
            }
        }

        return result ?? EmptyList;
    }

    private static readonly List<BadgeInfo> EmptyList = new(0);

    private static string UniqueBadgeKey(BadgeInfo b)
    {
        if (b.DocumentId > 0) return $"doc:{b.DocumentId}";
        return $"vec:{b.Source}:{b.BadgeKey}:{b.Title}";
    }

    private static void AddUnique(List<BadgeInfo> dst, HashSet<string> seen, List<BadgeInfo>? src)
    {
        if (src == null) return;
        foreach (BadgeInfo b in src)
        {
            if ((b.DocumentId > 0 || b.Source == BadgeSource.VibeGram) && seen.Add(UniqueBadgeKey(b)))
            {
                dst.Add(b);
            }
        }
    }

    public static string SourceLabel(BadgeSource source) => source switch
    {
        BadgeSource.Opexgram => "Opexgram",
        BadgeSource.ExteraGram => "exteraGram",
        BadgeSource.ExDesktop => "exDesktop",
        BadgeSource.VibeGram => "VibeGram",
        BadgeSource.AstraGram => "AstraGram",
        BadgeSource.PixelGram => "pixelGram",
        BadgeSource.VisualGram => "VisualGram",
        BadgeSource.Cherrygram => "Cherrygram",
        _ => source.ToString(),
    };

    public static string FormatDescription(BadgeInfo badge, long id, string? displayName = null)
    {
        string name = GetName(id, displayName);
        if (!string.IsNullOrWhiteSpace(badge.Caption))
        {
            string text = badge.Caption.Replace("{name}", name, StringComparison.Ordinal);
            return StripDoubleStars(text).Trim();
        }

        return badge.Source switch
        {
            BadgeSource.Opexgram => $"{name} поддержал разработку Opexgram",
            BadgeSource.ExteraGram => badge.Role == "developer"
                ? $"{name} — разработчик exteraGram"
                : $"{name} поддержал разработку AyuGram или exteraGram",
            BadgeSource.ExDesktop => string.IsNullOrEmpty(badge.Role)
                ? $"{name} — пользователь exDesktop"
                : $"{name} — exDesktop ({badge.Role})",
            BadgeSource.AstraGram => badge.Role == "developer"
                ? $"{name} — разработчик AstraGram"
                : $"{name} поддержал разработку AstraGram",
            BadgeSource.PixelGram => $"{name} — пользователь pixelGram",
            BadgeSource.VisualGram => badge.Role == "developer"
                ? $"{name} — разработчик VisualGram"
                : $"{name} поддержал разработку VisualGram",
            BadgeSource.Cherrygram => $"{name} — официальный аккаунт Cherrygram",
            _ => name,
        };
    }

    public static string FormatCombinedDescription(IReadOnlyList<BadgeInfo> badges, long id, string? displayName = null)
    {
        if (badges.Count == 0) return "";
        if (badges.Count == 1) return FormatDescription(badges[0], id, displayName);
        var sb = new StringBuilder();
        for (int i = 0; i < badges.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append(FormatDescription(badges[i], id, displayName));
        }
        return sb.ToString();
    }

    private static string StripDoubleStars(string s)
    {
        if (!s.Contains("**", StringComparison.Ordinal)) return s;
        return s.Replace("**", "", StringComparison.Ordinal);
    }

    private static async Task SyncLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.WhenAll(
                    SyncOneAsync("opex", OpexUrl, "opexgram.json", ParseOpexgram, d => _opex = d, token),
                    SyncExteraWithFallbackAsync(token),
                    SyncOneAsync("exdesktop", ExDesktopUrl, "exdesktop.json", ParseExDesktop, d => _exDesktop = d, token),
                    SyncOneAsync("vibe", VibeGramUrl, "vibegram.json", ParseVibeGram, d => _vibe = d, token),
                    SyncOneAsync("astra", AstraGramUrl, "astragram.json", ParseAstraGram, d => _astra = d, token),
                    SyncOneAsync("pixel", PixelGramUrl, "pixelgram.tsv", ParsePixelGramTsv, d => _pixel = d, token),
                    SyncOneAsync("visual", VisualGramUrl, "visualgram.json", ParseVisualGram, d => _visual = d, token, allowEmpty: true)
                ).ConfigureAwait(false);
                Log($"Sync done: opex={_opex.Count} extera={_extera.Count} exdesktop={_exDesktop.Count} vibe={_vibe.Count} astra={_astra.Count} pixel={_pixel.Count} visual={_visual.Count} cherry={_cherry.Count}");
            }
            catch (Exception ex)
            {
                Log($"SyncLoop error: {ex.GetType().Name}: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(15), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static async Task SyncExteraWithFallbackAsync(CancellationToken token)
    {
        bool ok = await SyncOneAsync("extera", ExteraUrl, "exteragram.json", ParseExteragram, d => _extera = d, token)
            .ConfigureAwait(false);
        if (!ok)
        {
            Log("exteraGram primary failed/empty, trying AyuGram desktop2 fallback mirror...");
            await SyncOneAsync("extera-ayu", AyuGramFallbackUrl, "exteragram.json", ParseExteragram, d => _extera = d, token)
                .ConfigureAwait(false);
        }
    }

    private static async Task<bool> SyncOneAsync(
        string label,
        string url,
        string cacheFile,
        Func<string, Dictionary<long, List<BadgeInfo>>> parser,
        Action<Dictionary<long, List<BadgeInfo>>> apply,
        CancellationToken token,
        bool allowEmpty = false)
    {
        try
        {
            using HttpResponseMessage resp = await Http.GetAsync(url, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                Log($"Sync {label} HTTP {(int)resp.StatusCode}");
                return false;
            }
            string body = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return false;

            Dictionary<long, List<BadgeInfo>> parsed = parser(body);
            if (parsed.Count > 0 || allowEmpty)
            {
                apply(parsed);
                SaveCache(cacheFile, body);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            Log($"Sync {label} error: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static void LoadAllFromCache()
    {
        TryLoadCache("opex", "opexgram.json", ParseOpexgram, d => _opex = d);
        TryLoadCache("extera", "exteragram.json", ParseExteragram, d => _extera = d);
        TryLoadCache("exdesktop", "exdesktop.json", ParseExDesktop, d => _exDesktop = d);
        TryLoadCache("vibe", "vibegram.json", ParseVibeGram, d => _vibe = d);
        TryLoadCache("astra", "astragram.json", ParseAstraGram, d => _astra = d);
        TryLoadCache("pixel", "pixelgram.tsv", ParsePixelGramTsv, d => _pixel = d);
        TryLoadCache("visual", "visualgram.json", ParseVisualGram, d => _visual = d);
        Log($"Cache loaded: opex={_opex.Count} extera={_extera.Count} exdesktop={_exDesktop.Count} vibe={_vibe.Count} astra={_astra.Count} pixel={_pixel.Count} visual={_visual.Count} cherry={_cherry.Count}");
    }

    private static void TryLoadCache(
        string label,
        string fileName,
        Func<string, Dictionary<long, List<BadgeInfo>>> parser,
        Action<Dictionary<long, List<BadgeInfo>>> apply)
    {
        try
        {
            string path = Path.Combine(CacheDir, fileName);
            if (!File.Exists(path)) return;
            string json = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
            var parsed = parser(json);
            if (parsed.Count > 0) apply(parsed);
        }
        catch (Exception ex)
        {
            Log($"LoadCache {label} error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void SaveCache(string fileName, string json)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            string path = Path.Combine(CacheDir, fileName);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static void AddBadge(Dictionary<long, List<BadgeInfo>> map, BadgeInfo badge)
    {
        if (badge.Id == 0 || badge.DocumentId <= 0) return;
        if (!map.TryGetValue(badge.Id, out List<BadgeInfo>? list))
        {
            list = new List<BadgeInfo>(1);
            map[badge.Id] = list;
        }

        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].DocumentId == badge.DocumentId)
            {
                if (string.IsNullOrEmpty(list[i].Caption) && !string.IsNullOrEmpty(badge.Caption))
                {
                    list[i] = badge;
                }
                return;
            }
        }

        list.Add(badge);
    }

    private static long ReadFlexibleLong(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long n))
        {
            return n;
        }
        if (el.ValueKind == JsonValueKind.String &&
            long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long s))
        {
            return s;
        }
        return 0;
    }

    public static Dictionary<long, List<BadgeInfo>> ParseOpexgram(string json)
    {
        var map = new Dictionary<long, List<BadgeInfo>>();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        long defaultDocId = DefaultOpexDocId;
        if (root.TryGetProperty("tier1_document_id", out JsonElement t1))
        {
            long v = ReadFlexibleLong(t1);
            if (v > 0) defaultDocId = v;
        }

        if (!root.TryGetProperty("badges", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 1) continue;
            long uid = ReadFlexibleLong(item[0]);
            if (uid == 0) continue;

            int tier = item.GetArrayLength() > 1 ? (int)ReadFlexibleLong(item[1]) : 1;
            long docId = item.GetArrayLength() > 2 ? ReadFlexibleLong(item[2]) : 0;
            int flags = item.GetArrayLength() > 3 ? (int)ReadFlexibleLong(item[3]) : 0;
            string caption = (item.GetArrayLength() > 4 && item[4].ValueKind == JsonValueKind.String)
                ? (item[4].GetString() ?? "")
                : "";

            AddBadge(map, new BadgeInfo(
                uid,
                docId > 0 ? docId : defaultDocId,
                caption,
                BadgeSource.Opexgram,
                Role: tier >= 2 ? $"tier{tier}" : "",
                Tier: tier > 0 ? tier : 1,
                Flags: flags));
        }

        return map;
    }

    public static Dictionary<long, List<BadgeInfo>> ParseExteragram(string json)
        => ParseExteraStyle(json, BadgeSource.ExteraGram, DefaultExteraDeveloperDocId, DefaultExteraSupporterDocId);

    public static Dictionary<long, List<BadgeInfo>> ParseAstraGram(string json)
        => ParseExteraStyle(json, BadgeSource.AstraGram, DefaultExteraDeveloperDocId, DefaultExteraSupporterDocId);

    public static Dictionary<long, List<BadgeInfo>> ParseVisualGram(string json)
        => ParseExteraStyle(json, BadgeSource.VisualGram, DefaultExteraDeveloperDocId, DefaultExteraSupporterDocId);

    public static Dictionary<long, List<BadgeInfo>> ParseExteraStyle(
        string json,
        BadgeSource source,
        long defaultDevDocId,
        long defaultSupporterDocId)
    {
        var map = new Dictionary<long, List<BadgeInfo>>();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        ParseIdArray(root, "developers", map, source, defaultDevDocId, "developer", 1);
        ParseIdArray(root, "officialChannels", map, source, defaultDevDocId, "developer", 1);
        ParseIdArray(root, "supporters", map, source, defaultSupporterDocId, "supporter", 0);
        ParseIdArray(root, "supporterChannels", map, source, defaultSupporterDocId, "supporter", 0);

        if (root.TryGetProperty("customBadges", out JsonElement customs) && customs.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in customs.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty("id", out JsonElement idEl)) continue;
                long uid = ReadFlexibleLong(idEl);
                if (uid == 0) continue;

                long docId = defaultSupporterDocId;
                string text = "";
                if (entry.TryGetProperty("badge", out JsonElement bEl) && bEl.ValueKind == JsonValueKind.Object)
                {
                    if (bEl.TryGetProperty("documentId", out JsonElement dEl))
                    {
                        long d = ReadFlexibleLong(dEl);
                        if (d > 0) docId = d;
                    }
                    if (bEl.TryGetProperty("text", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String)
                    {
                        text = tEl.GetString() ?? "";
                    }
                }

                AddBadge(map, new BadgeInfo(uid, docId, text, source, Role: "custom", Flags: 2));
            }
        }

        return map;
    }

    private static void ParseIdArray(
        JsonElement root,
        string propName,
        Dictionary<long, List<BadgeInfo>> map,
        BadgeSource source,
        long docId,
        string role,
        int flags)
    {
        if (!root.TryGetProperty(propName, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (JsonElement el in arr.EnumerateArray())
        {
            long uid = ReadFlexibleLong(el);
            if (uid != 0)
            {
                AddBadge(map, new BadgeInfo(uid, docId, "", source, Role: role, Flags: flags));
            }
        }
    }

    public static Dictionary<long, List<BadgeInfo>> ParsePixelGramTsv(string tsv)
    {
        var map = new Dictionary<long, List<BadgeInfo>>();
        if (string.IsNullOrWhiteSpace(tsv)) return map;

        using var reader = new StringReader(tsv);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            string[] parts = trimmed.Split('\t');
            if (parts.Length < 2) continue;
            if (!long.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long uid) || uid == 0)
            {
                continue;
            }
            if (!long.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long docId) || docId <= 0)
            {
                continue;
            }

            string emoji = parts.Length > 2 ? parts[2].Trim() : "";
            string caption = parts.Length > 3 ? string.Join('\t', parts.Skip(3)).Trim() : "";
            string title = string.IsNullOrEmpty(emoji) ? "pixelGram" : $"{emoji} pixelGram";

            AddBadge(map, new BadgeInfo(
                uid,
                docId,
                caption,
                BadgeSource.PixelGram,
                Role: "custom",
                Title: title,
                Icon: emoji));
        }

        return map;
    }

    public static Dictionary<long, List<BadgeInfo>> ParseExDesktop(string json)
    {
        var map = new Dictionary<long, List<BadgeInfo>>();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        var typeDefs = new Dictionary<string, (long DocId, string Text)>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("types", out JsonElement typesEl) && typesEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in typesEl.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                long emoji = p.Value.TryGetProperty("emoji", out JsonElement eEl) ? ReadFlexibleLong(eEl) : 0;
                string txt = (p.Value.TryGetProperty("text", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String)
                    ? (tEl.GetString() ?? "")
                    : "";
                typeDefs[p.Name] = (emoji, txt);
            }
        }

        ParseExDesktopArray(root, "users", typeDefs, map);
        ParseExDesktopArray(root, "channels", typeDefs, map);
        ParseExDesktopArray(root, "bots", typeDefs, map);
        ParseExDesktopArray(root, "trusted", typeDefs, map, fallbackType: "trusted");
        return map;
    }

    private static void ParseExDesktopArray(
        JsonElement root,
        string propName,
        Dictionary<string, (long DocId, string Text)> typeDefs,
        Dictionary<long, List<BadgeInfo>> map,
        string fallbackType = "default")
    {
        if (!root.TryGetProperty(propName, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array) return;

        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number || item.ValueKind == JsonValueKind.String)
            {
                long plainId = ReadFlexibleLong(item);
                if (plainId != 0)
                {
                    var def = typeDefs.TryGetValue(fallbackType, out var td) ? td : (DefaultExDesktopDocId, "");
                    AddBadge(map, new BadgeInfo(plainId, def.Item1 > 0 ? def.Item1 : DefaultExDesktopDocId, def.Item2, BadgeSource.ExDesktop, Role: fallbackType));
                }
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("id", out JsonElement idEl)) continue;
            long uid = ReadFlexibleLong(idEl);
            if (uid == 0) continue;

            string role = (item.TryGetProperty("type", out JsonElement typeEl) && typeEl.ValueKind == JsonValueKind.String)
                ? (typeEl.GetString() ?? fallbackType)
                : fallbackType;

            long docId = item.TryGetProperty("emoji", out JsonElement emEl) ? ReadFlexibleLong(emEl) : 0;
            string text = (item.TryGetProperty("text", out JsonElement txEl) && txEl.ValueKind == JsonValueKind.String)
                ? (txEl.GetString() ?? "")
                : "";

            if (typeDefs.TryGetValue(role, out var tdef))
            {
                if (docId <= 0) docId = tdef.DocId;
                if (string.IsNullOrEmpty(text)) text = tdef.Text;
            }

            if (docId <= 0)
            {
                docId = string.Equals(role, "developer", StringComparison.OrdinalIgnoreCase)
                    ? DefaultExDesktopDevDocId
                    : DefaultExDesktopDocId;
            }

            AddBadge(map, new BadgeInfo(uid, docId, text, BadgeSource.ExDesktop, Role: role));

            if (item.TryGetProperty("second", out JsonElement secEl) && secEl.ValueKind == JsonValueKind.Object)
            {
                long secDoc = secEl.TryGetProperty("emoji", out JsonElement seEl) ? ReadFlexibleLong(seEl) : 0;
                string secText = (secEl.TryGetProperty("text", out JsonElement stEl) && stEl.ValueKind == JsonValueKind.String)
                    ? (stEl.GetString() ?? "")
                    : "";
                if (secDoc > 0)
                {
                    AddBadge(map, new BadgeInfo(uid, secDoc, secText, BadgeSource.ExDesktop, Role: "custom", Flags: 2));
                }
            }
        }
    }

    public static Dictionary<long, List<BadgeInfo>> ParseVibeGram(string json)
    {
        var map = new Dictionary<long, List<BadgeInfo>>();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return map;

        foreach (JsonProperty prop in root.EnumerateObject())
        {
            if (!long.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out long uid) || uid == 0)
            {
                continue;
            }

            JsonElement obj = prop.Value;
            if (obj.ValueKind != JsonValueKind.Object) continue;

            var list = new List<BadgeInfo>();
            if (obj.TryGetProperty("badges", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
            {
                foreach (JsonElement b in arr.EnumerateArray())
                {
                    if (b.ValueKind != JsonValueKind.Object) continue;
                    BadgeInfo? info = ReadVibeBadgeObj(uid, b);
                    if (info != null) list.Add(info);
                }
            }
            else
            {
                BadgeInfo? info = ReadVibeBadgeObj(uid, obj);
                if (info != null) list.Add(info);
            }

            if (list.Count > 0)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var dedup = new List<BadgeInfo>(list.Count);
                AddUnique(dedup, seen, list);
                if (dedup.Count > 0)
                {
                    map[uid] = dedup;
                }
            }
        }

        return map;
    }

    private static BadgeInfo? ReadVibeBadgeObj(long uid, JsonElement b)
    {
        string key = b.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String ? (idEl.GetString() ?? "") : "";
        string title = b.TryGetProperty("title", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String ? (tEl.GetString() ?? "") : "VibeGram";
        string desc = b.TryGetProperty("description", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.String ? (dEl.GetString() ?? "") : "";
        string icon = b.TryGetProperty("icon", out JsonElement iEl) && iEl.ValueKind == JsonValueKind.String ? (iEl.GetString() ?? "") : "star_gem";
        string color = b.TryGetProperty("color", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String ? (cEl.GetString() ?? "#6C5CE7") : "#6C5CE7";
        string color2 = b.TryGetProperty("color2", out JsonElement c2El) && c2El.ValueKind == JsonValueKind.String ? (c2El.GetString() ?? "#A29BFE") : "#A29BFE";
        long docId = b.TryGetProperty("documentId", out JsonElement docEl) ? ReadFlexibleLong(docEl) : 0;
        if (docId <= 0) docId = DefaultVibeGramDocId;

        return new BadgeInfo(
            uid,
            docId,
            desc,
            BadgeSource.VibeGram,
            Role: key,
            Title: title,
            Icon: icon,
            ColorHex: color,
            Color2Hex: color2,
            BadgeKey: string.IsNullOrEmpty(key) ? title : key);
    }
}
