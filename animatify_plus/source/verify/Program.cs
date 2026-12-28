using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using HarmonyLib;
using MandaGram.PluginSdk;
using NeoPlugins.AnimatifyPlus;

static void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception("ASSERT FAILED: " + msg);
}

// 1. Test duration stretching logic
{
    double inDur = AnimatifyMotionConfig.StretchDuration(0.015, 0.0, 0.08);
    Assert(Math.Abs(inDur - AnimatifyMotionConfig.HoverInSeconds) < 1e-9, $"Expected hover-in {AnimatifyMotionConfig.HoverInSeconds}, got {inDur}");

    double outDur = AnimatifyMotionConfig.StretchDuration(0.015, 0.08, 0.0);
    Assert(Math.Abs(outDur - AnimatifyMotionConfig.HoverOutSeconds) < 1e-9, $"Expected hover-out {AnimatifyMotionConfig.HoverOutSeconds}, got {outDur}");

    double keepLong = AnimatifyMotionConfig.StretchDuration(0.25, 0.0, 1.0);
    Assert(Math.Abs(keepLong - 0.25) < 1e-9, $"Expected long duration untouched, got {keepLong}");

    Console.WriteLine("[OK] AnimatifyMotionConfig hover-in/out stretching");
}

// 2. Validate manifest.json with REAL PluginManifestParser + unique patchType check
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

// 3. Verify EVERY hook resolves + patches cleanly with 0Harmony against REAL installed DLLs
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
    ["MandaGram.Desktop"] = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(mgDir, "MandaGram.Desktop.dll")),
    ["ExpressiveAvalonia"] = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(mgDir, "ExpressiveAvalonia.dll")),
};
Assembly pluginAsm = typeof(AnimatifyMotionConfig).Assembly;

var harmony = new Harmony("animatify_plus.v1.verify");
foreach (JsonNode? item in hooksArr)
{
    var obj = item!.AsObject();
    string targetAsm = obj["targetAssembly"]!.GetValue<string>();
    // Mirror PluginHostRuntime.HookSearch() exact assembly filter!
    Assert(targetAsm.StartsWith("MandaGram.", StringComparison.Ordinal) || targetAsm.StartsWith("Avalonia", StringComparison.Ordinal),
        $"Assembly {targetAsm} is NOT scanned by PluginHostRuntime.HookSearch()!");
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

// 4. Verify runtime self-patch of ExpressiveAvalonia (MaterialMotion.Tween + TweenAnimation.Retarget)
MethodInfo patchExp = pluginAsm.GetType("NeoPlugins.AnimatifyPlus.AnimatifyRuntime", throwOnError: true)!
    .GetMethod("PatchExpressiveAvaloniaOnce", BindingFlags.Static | BindingFlags.Public)!;
int expCount = (int)patchExp.Invoke(null, null)!;
Assert(expCount == 2, $"Expected 2 ExpressiveAvalonia runtime patches, got {expCount}");
Console.WriteLine($"[OK] Runtime ExpressiveAvalonia Harmony patches PASSED ({expCount}/2)");

string pkgPath = Path.GetFullPath(@"..\out\animatify_plus.mgplugin");
Assert(File.Exists(pkgPath), "animatify_plus.mgplugin missing");
Console.WriteLine($"[OK] ALL {hooksArr.Count} HOOKS VERIFIED! Package: {pkgPath} ({new FileInfo(pkgPath).Length} bytes)");
