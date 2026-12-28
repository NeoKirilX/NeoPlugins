using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using HarmonyLib;

namespace NeoPlugins.AnimatifyPlus;

/// <summary>
/// Animatify+ runtime engine (@NeoKirilX &amp; @NeoPlugins):
/// - Smooths all ExpressiveAvalonia MaterialRipple state-layer fades (15ms snap -> 180ms in / 280ms out).
/// - Lazily attaches GPU-friendly BrushTransition / DoubleTransition on hovered native controls.
/// - Attaches vsync-synced exponential smooth scroll to every ScrollViewer in the window.
/// </summary>
public static class AnimatifyMotionConfig
{
    public const double HoverInSeconds = 0.13;
    public const double HoverOutSeconds = 0.18;
    public const double FocusSeconds = 0.15;
    public const double InstantThresholdSeconds = 0.05;

    public static double StretchDuration(double currentDuration, double from, double to)
    {
        if (!double.IsFinite(currentDuration) || currentDuration <= 0.0)
        {
            return currentDuration;
        }

        if (currentDuration > InstantThresholdSeconds)
        {
            return currentDuration;
        }

        if (to > from)
        {
            return HoverInSeconds;
        }

        if (to < from)
        {
            return HoverOutSeconds;
        }

        return FocusSeconds;
    }
}

internal static class AnimatifyRuntime
{
    private static readonly ConditionalWeakTable<Window, object> AttachedWindows = new();
    private static readonly ConditionalWeakTable<Control, object> TransitionedControls = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> OwnerFieldCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> ValueFieldCache = new();
    private static readonly Easing SmoothEasing = new CubicEaseOut();
    private static readonly object Marker = new();

    private static readonly TimeSpan BgHoverDuration = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan OpacityHoverDuration = TimeSpan.FromMilliseconds(140);
    private static bool _expressivePatched;
    private static int _logCount;
    private static readonly object PatchGate = new();
    private static readonly object LogGate = new();

    internal static void Log(string msg)
    {
        if (_logCount > 40) return;
        _logCount++;
        try
        {
            lock (LogGate)
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MandaGram", "data", "plugins", "animatify_plus");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "debug.log"), $"{DateTime.UtcNow:HH:mm:ss.fff} {msg}\n");
            }
        }
        catch { }
    }

    internal static void AttachToWindow(object? windowObj)
    {
        int exp = PatchExpressiveAvaloniaOnce();
        Log($"AttachToWindow expPatched={exp}");

        if (windowObj is not Window window)
        {
            return;
        }

        if (AttachedWindows.TryGetValue(window, out _))
        {
            return;
        }

        AttachedWindows.Add(window, Marker);

        InjectGlobalHoverStyles(window);

        if (window.GetType().GetField("SettingsHost", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(window) is Control settingsHost)
        {
            settingsHost.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.IsVisibleProperty && settingsHost.IsVisible)
                {
                    ViewMotion.AnimateEnter(settingsHost, fromOpacity: 0.0, fromX: 0.0, fromY: 14.0, durationSeconds: 0.24);
                }
            };
        }

        window.AddHandler(InputElement.PointerWheelChangedEvent, SmoothScrollEngine.HandleWheel, RoutingStrategies.Tunnel, handledEventsToo: false);
        window.AddHandler(InputElement.PointerEnteredEvent, OnPointerEnteredTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static void InjectGlobalHoverStyles(Window window)
    {
        try
        {
            // Pure Opacity transitions only on hover overlay layers (avoids Avalonia BrushTransition white-flash from #00FFFFFF).
            Transitions BuildOpacityTransition() => new()
            {
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = OpacityHoverDuration, Easing = SmoothEasing },
            };

            window.Styles.Add(new Style(x => x.OfType<Button>().Class("chatChrome").Template().OfType<Border>().Name("ChromeHover"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, BuildOpacityTransition()) },
            });
            window.Styles.Add(new Style(x => x.OfType<Button>().Class("pinHost").Template().OfType<Border>().Name("PinHover"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, BuildOpacityTransition()) },
            });
            window.Styles.Add(new Style(x => x.OfType<Border>().Name("ActionHover"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, BuildOpacityTransition()) },
            });
            window.Styles.Add(new Style(x => x.OfType<Button>().Template().OfType<Border>().Name("ActionHover"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, BuildOpacityTransition()) },
            });
            Log("Injected pure-opacity hover transition styles (no white BrushTransition flash)");
        }
        catch (Exception ex)
        {
            Log($"InjectGlobalHoverStyles error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static int PatchExpressiveAvaloniaOnce()
    {
        lock (PatchGate)
        {
            if (_expressivePatched)
            {
                return 2;
            }

            int patched = 0;
            try
            {
                Assembly? expAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => !a.IsDynamic && string.Equals(a.GetName().Name, "ExpressiveAvalonia", StringComparison.Ordinal));
                if (expAsm == null)
                {
                    return 0;
                }

                var harmony = new Harmony("neoplugins.animatify_plus.expressive");

                Type? motionType = expAsm.GetType("ExpressiveAvalonia.Theming.MaterialMotion");
                MethodInfo? tweenMethod = motionType?.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "Tween" && m.GetParameters().Length == 7);
                MethodInfo? tweenPrefix = typeof(MaterialTweenPatch).GetMethod(nameof(MaterialTweenPatch.OnPrefix), BindingFlags.Static | BindingFlags.Public);
                if (tweenMethod != null && tweenPrefix != null)
                {
                    harmony.Patch(tweenMethod, prefix: new HarmonyMethod(tweenPrefix));
                    patched++;
                }

                Type? tweenAnimType = expAsm.GetType("ExpressiveAvalonia.Theming.MaterialMotion+TweenAnimation");
                MethodInfo? retargetMethod = tweenAnimType?.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "Retarget" && m.GetParameters().Length == 2);
                MethodInfo? retargetPrefix = typeof(MaterialTweenRetargetPatch).GetMethod(nameof(MaterialTweenRetargetPatch.OnPrefix), BindingFlags.Static | BindingFlags.Public);
                if (retargetMethod != null && retargetPrefix != null)
                {
                    harmony.Patch(retargetMethod, prefix: new HarmonyMethod(retargetPrefix));
                    patched++;
                }

                _expressivePatched = patched > 0;
            }
            catch { }

            return patched;
        }
    }

    private static void OnPointerEnteredTunnel(object? sender, PointerEventArgs e)
    {
        if (e.Source is not Visual visual)
        {
            return;
        }

        // Walk up a few levels from the hovered child (e.g. TextBlock/PathIcon inside a Button).
        Visual? cur = visual;
        for (int depth = 0; cur != null && depth < 5; depth++)
        {
            if (cur is Control ctrl && ShouldAddHoverTransitions(ctrl))
            {
                EnsureHoverTransitions(ctrl);
            }

            if (cur is Window)
            {
                break;
            }

            cur = cur.GetVisualParent();
        }
    }

    private static bool ShouldAddHoverTransitions(Control ctrl)
    {
        if (TransitionedControls.TryGetValue(ctrl, out _))
        {
            return false;
        }

        if (ctrl is Button ||
            ctrl is ToggleButton ||
            ctrl is RepeatButton ||
            ctrl is MenuItem ||
            ctrl is ListBoxItem ||
            ctrl is ComboBoxItem ||
            ctrl is TabItem ||
            ctrl is RadioButton ||
            ctrl is CheckBox)
        {
            return true;
        }

        if (ctrl is Border border)
        {
            string name = border.Name ?? "";
            if (name.Contains("Hover", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Skip message bubbles so we never interfere with exmoji frameless bubbles.
            if (border.Classes.Contains("bubble") || border.GetType().Name.Contains("Bubble", StringComparison.Ordinal))
            {
                return false;
            }

            if (border.Cursor != null && border.Background != null)
            {
                return true;
            }
        }

        return false;
    }

    private static void EnsureHoverTransitions(Control ctrl)
    {
        TransitionedControls.Add(ctrl, Marker);

        try
        {
            AttachTransitionsToControl(ctrl);

            // Also smooth visual template layers inside buttons/tabs/dock items (e.g. circular hover pills).
            if (ctrl is Button || ctrl is ToggleButton || ctrl is ListBoxItem || ctrl is TabItem || ctrl is MenuItem)
            {
                AttachTransitionsToTemplateChildren(ctrl, maxDepth: 3);
            }
        }
        catch { }
    }

    private static void AttachTransitionsToTemplateChildren(Visual root, int maxDepth)
    {
        if (maxDepth <= 0) return;
        foreach (Visual child in root.GetVisualChildren())
        {
            if (child is Control c && !TransitionedControls.TryGetValue(c, out _))
            {
                if (c is Border || c is Panel || c is Avalonia.Controls.Presenters.ContentPresenter)
                {
                    // Skip text/icon content and recycled media containers.
                    if (c is not ListBox && c is not ScrollViewer && !c.Classes.Contains("bubble"))
                    {
                        AttachTransitionsToControl(c, includeOpacityForHoverLayer: true);
                    }
                }
            }

            if (child is not Button && child is not ToggleButton && child is not ListBoxItem)
            {
                AttachTransitionsToTemplateChildren(child, maxDepth - 1);
            }
        }
    }

    private static void AttachTransitionsToControl(Control ctrl, bool includeOpacityForHoverLayer = false)
    {
        TransitionedControls.TryAdd(ctrl, Marker);

        // Skip Button.dock completely to prevent #00FFFFFF white-flash on rapid sweeps across the dock.
        if (ctrl.Classes.Contains("dock"))
        {
            return;
        }

        Transitions list = ctrl.Transitions ?? new Transitions();
        bool changed = false;

        string name = ctrl.Name ?? "";
        bool isHoverLayer = name.Contains("Hover", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Pill", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Highlight", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Indicator", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("State", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Selection", StringComparison.OrdinalIgnoreCase) ||
                            (includeOpacityForHoverLayer && ctrl is Border && ctrl.Opacity < 0.99);

        if (isHoverLayer && !HasTransition(list, Visual.OpacityProperty))
        {
            list.Add(new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = OpacityHoverDuration,
                Easing = SmoothEasing,
            });
            changed = true;
        }

        // Only add BrushTransition on controls with a non-transparent opaque starting brush (prevents white flash).
        if (!isHoverLayer && HasOpaqueBackground(ctrl))
        {
            if (ctrl is TemplatedControl && !HasTransition(list, TemplatedControl.BackgroundProperty))
            {
                list.Add(new BrushTransition
                {
                    Property = TemplatedControl.BackgroundProperty,
                    Duration = BgHoverDuration,
                    Easing = SmoothEasing,
                });
                changed = true;
            }
            else if (ctrl is Border && !HasTransition(list, Border.BackgroundProperty))
            {
                list.Add(new BrushTransition
                {
                    Property = Border.BackgroundProperty,
                    Duration = BgHoverDuration,
                    Easing = SmoothEasing,
                });
                changed = true;
            }
        }

        if (changed && ctrl.Transitions == null)
        {
            ctrl.Transitions = list;
        }
    }

    private static bool HasOpaqueBackground(Control ctrl)
    {
        Avalonia.Media.IBrush? bg = ctrl switch
        {
            Avalonia.Controls.Primitives.TemplatedControl tc => tc.Background,
            Border b => b.Background,
            Panel p => p.Background,
            _ => null,
        };
        return bg is Avalonia.Media.ISolidColorBrush sb && sb.Color.A >= 40 && sb.Opacity >= 0.15;
    }

    private static bool HasTransition(Transitions transitions, AvaloniaProperty prop)
    {
        foreach (ITransition t in transitions)
        {
            if (t.Property == prop)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsMaterialRipple(object? owner)
    {
        return owner != null && string.Equals(owner.GetType().Name, "MaterialRipple", StringComparison.Ordinal);
    }

    internal static object? GetTweenOwner(object? tweenInstance)
    {
        if (tweenInstance == null) return null;
        FieldInfo? f = OwnerFieldCache.GetOrAdd(
            tweenInstance.GetType(),
            static t => t.GetField("_owner", BindingFlags.Instance | BindingFlags.NonPublic));
        return f?.GetValue(tweenInstance);
    }

    internal static double GetTweenValue(object? tweenInstance, double fallback)
    {
        if (tweenInstance == null) return fallback;
        FieldInfo? f = ValueFieldCache.GetOrAdd(
            tweenInstance.GetType(),
            static t => t.GetField("_value", BindingFlags.Instance | BindingFlags.NonPublic));
        return f?.GetValue(tweenInstance) is double v ? v : fallback;
    }
}

public static class MainWindowOpenedPatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            AnimatifyRuntime.AttachToWindow(__instance);
        }
        catch { }
    }
}

public static class MaterialTweenPatch
{
    private static bool _logged;

    public static void OnPrefix(Control owner, double from, double to, ref double durationSeconds, double delaySeconds)
    {
        try
        {
            if (delaySeconds == 0.0 && AnimatifyRuntime.IsMaterialRipple(owner))
            {
                double next = AnimatifyMotionConfig.StretchDuration(durationSeconds, from, to);
                if (!_logged && next != durationSeconds)
                {
                    _logged = true;
                    AnimatifyRuntime.Log($"MaterialTweenPatch hit: {durationSeconds} -> {next} (from={from}, to={to})");
                }
                durationSeconds = next;
            }
        }
        catch { }
    }
}

public static class MaterialTweenRetargetPatch
{
    public static void OnPrefix(object __instance, double to, ref double durationSeconds)
    {
        try
        {
            object? owner = AnimatifyRuntime.GetTweenOwner(__instance);
            if (AnimatifyRuntime.IsMaterialRipple(owner))
            {
                double cur = AnimatifyRuntime.GetTweenValue(__instance, to);
                durationSeconds = AnimatifyMotionConfig.StretchDuration(durationSeconds, cur, to);
            }
        }
        catch { }
    }
}

public static class SettingsSectionSwitchPatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            if (__instance.GetType().GetField("SectionHost", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(__instance)
                is ContentControl host && host.Content is Control content)
            {
                ViewMotion.AnimateEnter(content, fromOpacity: 0.0, fromX: 0.0, fromY: 12.0, durationSeconds: 0.24);
            }
        }
        catch { }
    }
}

public static class SettingsOpenNestedPatch
{
    public static void OnPostfix(Control view)
    {
        try
        {
            if (view != null)
            {
                ViewMotion.AnimateEnter(view, fromOpacity: 0.0, fromX: 18.0, fromY: 0.0, durationSeconds: 0.22);
            }
        }
        catch { }
    }
}

public static class PrivacyRenderRootPatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            if (__instance is Control pane)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ViewMotion.AnimatePrivacyRows(pane), Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }
        catch { }
    }
}

public static class DevicesRenderPatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            if (__instance is Control pane)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ViewMotion.AnimatePrivacyRows(pane), Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }
        catch { }
    }
}

public static class ChatFolderSwitchPatch
{
    private static readonly ConditionalWeakTable<object, string> LastFolders = new();

    public static void OnPrefix(object __instance, object next)
    {
        try
        {
            string nextKey = next?.ToString() ?? "";
            LastFolders.TryGetValue(__instance, out string? prevKey);
            if (string.Equals(prevKey, nextKey, StringComparison.Ordinal))
            {
                return;
            }

            LastFolders.AddOrUpdate(__instance, nextKey);

            if (__instance.GetType().GetField("Rows", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(__instance)
                is Control rowsControl)
            {
                ViewMotion.AnimateEnter(rowsControl, fromOpacity: 0.35, fromX: 14.0, fromY: 0.0, durationSeconds: 0.21);
            }
        }
        catch { }
    }
}

public static class ConversationOpenPatch
{
    private static readonly ConditionalWeakTable<object, string> LastChats = new();

    public static void OnPrefix(object __instance, object key)
    {
        try
        {
            string nextKey = key?.ToString() ?? "";
            LastChats.TryGetValue(__instance, out string? prevKey);
            if (string.Equals(prevKey, nextKey, StringComparison.Ordinal))
            {
                return;
            }

            LastChats.AddOrUpdate(__instance, nextKey);

            if (__instance is Control view)
            {
                ViewMotion.AnimateEnter(view, fromOpacity: 0.45, fromX: 0.0, fromY: 10.0, durationSeconds: 0.20);
            }
        }
        catch { }
    }
}

public static class SidebarImageFadePatch
{
    [ThreadStatic]
    private static bool _wasEmpty;
    private static PropertyInfo? _hasImageProp;

    public static void OnPrefix(object __instance)
    {
        try
        {
            _hasImageProp ??= __instance.GetType().GetProperty("HasImage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _wasEmpty = _hasImageProp?.GetValue(__instance) is not true;
        }
        catch
        {
            _wasEmpty = false;
        }
    }

    public static void OnPostfix(object __instance)
    {
        try
        {
            if (_wasEmpty && __instance is Control avatar && avatar.IsVisible)
            {
                ViewMotion.AnimateEnter(avatar, fromOpacity: 0.0, fromX: 0.0, fromY: 0.0, durationSeconds: 0.24);
            }
        }
        catch { }
        finally
        {
            _wasEmpty = false;
        }
    }
}

public static class ShellViewSyncPatch
{
    private static readonly ConditionalWeakTable<object, string> LastActiveHost = new();
    private static readonly ConcurrentDictionary<(Type, string), FieldInfo?> HostFieldCache = new();

    public static void OnPostfix(object __instance)
    {
        try
        {
            Type t = __instance.GetType();
            Control? profileHost = GetControlField(__instance, t, "ProfileHost");
            Control? agentorHost = GetControlField(__instance, t, "AgentorWorkspaceHost");
            Control? chatWorkspace = GetControlField(__instance, t, "ChatWorkspace");

            string activeName;
            Control? activeControl;
            if (profileHost?.IsVisible == true)
            {
                activeName = "profile";
                activeControl = profileHost;
            }
            else if (agentorHost?.IsVisible == true)
            {
                activeName = "agentor";
                activeControl = agentorHost;
            }
            else if (chatWorkspace?.IsVisible == true)
            {
                activeName = "chats";
                activeControl = chatWorkspace;
            }
            else
            {
                return;
            }

            LastActiveHost.TryGetValue(__instance, out string? prev);
            if (string.Equals(prev, activeName, StringComparison.Ordinal))
            {
                return;
            }

            LastActiveHost.AddOrUpdate(__instance, activeName);
            if (prev != null && activeControl != null)
            {
                ViewMotion.AnimateEnter(activeControl, fromOpacity: 0.0, fromX: 0.0, fromY: 12.0, durationSeconds: 0.24);
            }
        }
        catch { }
    }

    private static Control? GetControlField(object inst, Type t, string name)
    {
        FieldInfo? f = HostFieldCache.GetOrAdd((t, name), static k => k.Item1.GetField(k.Item2, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        return f?.GetValue(inst) as Control;
    }
}
