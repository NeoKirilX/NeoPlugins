using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using HarmonyLib;
using MandaGram.PluginSdk;
using NeoPlugins.BadgesPlus;

static void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception("ASSERT FAILED: " + msg);
}

// 1. Test Opexgram parser (primary only, positive + negative ids, caption)
{
    string json = """
    {"version":156,"tier1_document_id":5846172856110555496,"badges":[[-4498923567,1,0,0],[12345,3,5845881859191350087,0,"мяу"]]}
    """;
    var map = BadgeStore.ParseOpexgram(json);
    Assert(map.Count == 2, $"Expected 2 opex entries, got {map.Count}");
    Assert(map[-4498923567][0].DocumentId == 5846172856110555496L, "default opex doc id wrong");
    Assert(map[12345][0].DocumentId == 5845881859191350087L && map[12345][0].Caption == "мяу", "opex caption wrong");
    Console.WriteLine("[OK] Opexgram parser (primary only, negative chat ids + captions)");
}

// 2. Test exteraGram parser (developers, supporters, channels, customBadges)
{
    string json = """
    {"developers":[1],"officialChannels":[-1001],"supporters":[2],"supporterChannels":[-1002],"customBadges":[{"id":3,"badge":{"documentId":"5229027828527309057","text":"**Test** {name}"}}]}
    """;
    var map = BadgeStore.ParseExteragram(json);
    Assert(map.Count == 5, $"Expected 5 extera entries, got {map.Count}");
    Assert(map[1][0].DocumentId == BadgeStore.DefaultExteraDeveloperDocId, "dev doc wrong");
    Assert(map[2][0].DocumentId == BadgeStore.DefaultExteraSupporterDocId, "supporter doc wrong");
    Assert(map[3][0].DocumentId == 5229027828527309057L, "custom doc wrong");
    string desc = BadgeStore.FormatDescription(map[3][0], 3, "Kiril");
    Assert(desc == "Test Kiril", $"Unexpected description: '{desc}'");
    Console.WriteLine("[OK] exteraGram parser + markdown/name formatting");
}

// 3. Test exDesktop parser (types + users + second badge)
{
    string json = """
    {"types":{"developer":{"emoji":"5195201666831396473","text":""},"helper":{"emoji":"5195036594058343141","text":"Helper"}},"users":[{"id":10,"type":"developer","second":{"emoji":"5116574228824458340","text":"Отпуск"}},{"id":20,"type":"helper"}],"trusted":[30]}
    """;
    var map = BadgeStore.ParseExDesktop(json);
    Assert(map[10].Count == 2, $"Expected 2 badges for user 10 (primary + second), got {map[10].Count}");
    Assert(map[20][0].DocumentId == 5195036594058343141L && map[20][0].Caption == "Helper", "helper type lookup failed");
    Assert(map[30][0].DocumentId == BadgeStore.DefaultExDesktopDocId, "trusted fallback failed");
    Console.WriteLine("[OK] exDesktop parser (types + secondary badge + trusted)");
}

// 3b. Test VibeGram parser (gradient vector star_gem badge)
{
    string json = """
    {"8628855100":{"id":"vibegram_premium","title":"VibeGram Founder","description":"Original VibeGram Supporter","icon":"star_gem","color":"#6C5CE7","color2":"#A29BFE","verified":true}}
    """;
    var map = BadgeStore.ParseVibeGram(json);
    Assert(map[8628855100].Count == 1, "Expected 1 vibegram badge");
    Assert(map[8628855100][0].Source == BadgeSource.VibeGram && map[8628855100][0].Title == "VibeGram Founder", "vibegram parse mismatch");
    Assert(map[8628855100][0].DocumentId == BadgeStore.DefaultVibeGramDocId, "vibegram adaptive docId mismatch");
    Console.WriteLine("[OK] VibeGram parser (VibeGram_Adaptive custom emoji fallback)");
}

// 3c. Test AstraGram parser (string IDs + customBadges)
{
    string json = """
    {"developers":["602478069","7715862489"],"officialChannels":["1388997096"],"supporters":["319240542"],"supporterChannels":[],"customBadges":[{"id":"846514744","badge":{"documentId":"6136469751481763209","text":"First Contributor~"}}]}
    """;
    var map = BadgeStore.ParseAstraGram(json);
    Assert(map.Count == 5, $"Expected 5 astragram entries, got {map.Count}");
    Assert(map[602478069][0].Source == BadgeSource.AstraGram && map[602478069][0].Role == "developer", "astragram dev wrong");
    Assert(map[846514744][0].DocumentId == 6136469751481763209L && map[846514744][0].Caption == "First Contributor~", "astragram custom wrong");
    Console.WriteLine("[OK] AstraGram parser (string IDs + customBadges)");
}

// 3d. Test pixelGram TSV parser
{
    string tsv = "# comment line\n\n1061520526\t5393290824152789691\t🍓\tыыыыы клубника\n";
    var map = BadgeStore.ParsePixelGramTsv(tsv);
    Assert(map.Count == 1, $"Expected 1 pixelgram entry, got {map.Count}");
    Assert(map[1061520526][0].Source == BadgeSource.PixelGram, "pixelgram source wrong");
    Assert(map[1061520526][0].DocumentId == 5393290824152789691L, "pixelgram docId wrong");
    Assert(map[1061520526][0].Caption == "ыыыыы клубника", "pixelgram caption wrong");
    Console.WriteLine("[OK] pixelGram TSV parser");
}

// 3e. Test VisualGram parser (empty valid + AyuGram extra metadata fields)
{
    string emptyJson = """
    {"developers":[],"officialChannels":[],"supporters":[],"supporterChannels":[],"customBadges":[],"donateUsername":"@visualGram_app"}
    """;
    var emptyMap = BadgeStore.ParseVisualGram(emptyJson);
    Assert(emptyMap.Count == 0, "Expected 0 visualgram entries for empty json");

    string ayuJson = """
    {"developers":[749218],"officialChannels":[1172503281],"supporters":[50],"supporterChannels":[1001573795],"customBadges":[],"donateUsername":"@ayugramOwner","lastUpdated":"2026-12-28T10:07:48Z"}
    """;
    var ayuMap = BadgeStore.ParseExteragram(ayuJson);
    Assert(ayuMap.Count == 4, $"Expected 4 ayugram mirror entries, got {ayuMap.Count}");
    Console.WriteLine("[OK] VisualGram empty JSON + AyuGram desktop2 mirror schema");
}

// 3f. Test hardcoded Cherrygram official badges (owner + -100 channel lookup)
{
    var owner = BadgeStore.GetAllBadges(282287840L);
    Assert(owner.Any(b => b.Source == BadgeSource.Cherrygram && b.DocumentId == BadgeStore.CherryEmojiVerifiedBraDocId), "Cherrygram owner badge missing");
    var ch = BadgeStore.GetAllBadges(-1001776033848L);
    Assert(ch.Any(b => b.Source == BadgeSource.Cherrygram && b.DocumentId == BadgeStore.CherryEmojiVerifiedDocId), "Cherrygram channel -100 lookup missing");
    Console.WriteLine("[OK] Cherrygram hardcoded official badges (owner + -100 channels)");
}

// 4. Validate manifest.json with REAL PluginManifestParser + unique patchType check
string manifestPath = Path.GetFullPath(@"..\manifest.json");
ManifestResult parsed = PluginManifestParser.Parse(File.ReadAllBytes(manifestPath));
Assert(parsed.Ok, $"Manifest invalid: {parsed.Reason}");

var hooksArr = JsonNode.Parse(parsed.Manifest!.HooksJson!)!.AsArray();
var patchIds = new HashSet<string>(StringComparer.Ordinal);
foreach (JsonNode? item in hooksArr)
{
    string id = item!["patchType"]!.GetValue<string>();
    Assert(patchIds.Add(id), $"DUPLICATE HOOK patchType: {id}");
}
Console.WriteLine($"[OK] PluginManifestParser + unique patchType PASSED ({hooksArr.Count} hooks)");

// 5. Verify EVERY hook resolves + patches cleanly with 0Harmony against REAL installed DLLs
static string Canonical(Type type)
{
    if (type.IsByRef) return Canonical(type.GetElementType()!) + "&";
    if (type.IsArray) return Canonical(type.GetElementType()!) + "[]";
    if (!type.IsGenericType) return type.FullName ?? type.Name;
    string def = type.GetGenericTypeDefinition().FullName ?? type.Name;
    int tick = def.IndexOf('`');
    if (tick >= 0) def = def[..tick];
    return def + "<" + string.Join(",", type.GetGenericArguments().Select(Canonical)) + ">";
}

string mgDir = @"C:\Users\Милана\AppData\Local\Programs\MandaGram";
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    string cand = Path.Combine(mgDir, name.Name + ".dll");
    return File.Exists(cand) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(cand) : null;
};

var loadedAssemblies = new Dictionary<string, Assembly>(StringComparer.Ordinal)
{
    ["MandaGram.Core"] = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(mgDir, "MandaGram.Core.dll")),
    ["MandaGram.Desktop"] = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(mgDir, "MandaGram.Desktop.dll")),
};
Assembly pluginAsm = typeof(BadgeStore).Assembly;

var harmony = new Harmony("badges_plus.v2.verify");
foreach (JsonNode? item in hooksArr)
{
    var obj = item!.AsObject();
    string targetAsm = obj["targetAssembly"]!.GetValue<string>();
    string targetType = obj["targetType"]!.GetValue<string>();
    string targetMethod = obj["targetMethod"]!.GetValue<string>();
    string returnType = obj["returnType"]!.GetValue<string>();
    bool isStatic = obj["static"]!.GetValue<bool>();
    int genericArity = obj["genericArity"]!.GetValue<int>();
    var paramTypes = obj["parameterTypes"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
    string patchTypeName = obj["patchType"]!.GetValue<string>();
    string? prefixName = obj["prefix"]?.GetValue<string>();
    string? postfixName = obj["postfix"]?.GetValue<string>();

    Type t = loadedAssemblies[targetAsm].GetType(targetType, throwOnError: true)!;
    MethodInfo[] matches = t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
        .Where(m => m.Name == targetMethod && m.IsStatic == isStatic && m.GetGenericArguments().Length == genericArity)
        .Where(m => Canonical(m.ReturnType) == returnType)
        .Where(m => m.GetParameters().Select(p => Canonical(p.ParameterType)).SequenceEqual(paramTypes, StringComparer.Ordinal))
        .ToArray();

    if (matches.Length != 1)
    {
        var cands = t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => m.Name == targetMethod)
            .Select(m => $"  static={m.IsStatic} ret={Canonical(m.ReturnType)} ({string.Join(", ", m.GetParameters().Select(p => Canonical(p.ParameterType)))})");
        throw new Exception($"Expected 1 match for {targetType}.{targetMethod}, got {matches.Length}. Candidates:\n" + string.Join("\n", cands));
    }

    Type patchType = pluginAsm.GetType(patchTypeName, throwOnError: true)!;
    MethodInfo? prefix = prefixName != null ? AccessTools.Method(patchType, prefixName) : null;
    MethodInfo? postfix = postfixName != null ? AccessTools.Method(patchType, postfixName) : null;
    Assert(prefix != null || postfix != null, $"Missing patch method on {patchTypeName}");

    harmony.Patch(matches[0],
        prefix != null ? new HarmonyMethod(prefix) : null,
        postfix != null ? new HarmonyMethod(postfix) : null);
    Console.WriteLine($"[OK] Harmony patched {targetType}.{targetMethod} via {patchTypeName}");
}
harmony.UnpatchAll(harmony.Id);

string pkgPath = Path.GetFullPath(@"..\out\badges_plus.mgplugin");
Assert(File.Exists(pkgPath), "badges_plus.mgplugin missing");
Console.WriteLine($"[OK] ALL {hooksArr.Count} HOOKS VERIFIED! Package: {pkgPath} ({new FileInfo(pkgPath).Length} bytes)");
