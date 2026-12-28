using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace NeoPlugins.BadgesPlus;

internal sealed class BadgeStripState
{
    internal readonly StackPanel Panel;
    internal readonly List<BadgeIconLoader.IconSubscription> Subs = new();
    internal string Key = "";

    internal BadgeStripState(StackPanel panel)
    {
        Panel = panel;
    }

    internal void Clear()
    {
        foreach (var s in Subs)
        {
            s.Dispose();
        }
        Subs.Clear();
        Panel.Children.Clear();
        Key = "";
        Panel.IsVisible = false;
    }
}

internal static class BadgeRuntime
{
    private static readonly ConcurrentDictionary<(Type, string), PropertyInfo?> PropCache = new();
    private static readonly ConcurrentDictionary<(Type, string), FieldInfo?> FieldCache = new();
    private static readonly ConditionalWeakTable<Control, BadgeStripState> Strips = new();

    private static Type? _userEmojiStatusType;
    private static ConstructorInfo? _userEmojiStatusCtor;
    private static FieldInfo? _emojiStatusBackingField;
    private static MethodInfo? _userProfileCloneMethod;

    internal static object? GetProp(object? obj, string name)
    {
        if (obj == null) return null;
        PropertyInfo? p = PropCache.GetOrAdd((obj.GetType(), name), static k => k.Item1.GetProperty(k.Item2, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        return p?.GetValue(obj);
    }

    internal static object? GetField(object? obj, string name)
    {
        if (obj == null) return null;
        FieldInfo? f = FieldCache.GetOrAdd((obj.GetType(), name), static k => k.Item1.GetField(k.Item2, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        return f?.GetValue(obj);
    }

    private static readonly ConcurrentDictionary<Type, MethodInfo?> GetSummaryCache = new();

    internal static bool IsSavedMessagesChat(object? session, long chatId)
    {
        if (session == null || chatId == 0) return false;
        try
        {
            object? chats = GetProp(session, "Chats");
            if (chats == null) return false;
            MethodInfo? getSummary = GetSummaryCache.GetOrAdd(
                chats.GetType(),
                static t => t.GetMethod("GetSummary", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, new[] { typeof(long) }));
            object? summary = getSummary?.Invoke(chats, new object[] { chatId });
            return summary != null && GetProp(summary, "IsSavedMessages") is true;
        }
        catch
        {
            return false;
        }
    }

    internal static string BuildFullName(object? user)
    {
        if (user == null) return "";
        string first = GetProp(user, "FirstName") as string ?? "";
        string last = GetProp(user, "LastName") as string ?? "";
        return string.IsNullOrEmpty(last) ? first : (string.IsNullOrEmpty(first) ? last : $"{first} {last}");
    }

    internal static void RecordUserObject(object? user)
    {
        if (user == null) return;
        if (GetProp(user, "Id") is long id && id > 0)
        {
            string name = BuildFullName(user);
            if (!string.IsNullOrEmpty(name))
            {
                BadgeStore.RecordName(id, name);
            }
        }
    }

    internal static object? CreateUserEmojiStatus(long docId)
    {
        try
        {
            if (_userEmojiStatusCtor == null)
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "MandaGram.Core") continue;
                    _userEmojiStatusType = asm.GetType("MandaGram.Core.UserEmojiStatus");
                    _userEmojiStatusCtor = _userEmojiStatusType?.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .FirstOrDefault(c => c.GetParameters().Length >= 1);
                    break;
                }
            }

            if (_userEmojiStatusCtor == null) return null;
            ParameterInfo[] ps = _userEmojiStatusCtor.GetParameters();
            object?[] args = new object?[ps.Length];
            args[0] = docId;
            for (int i = 1; i < ps.Length; i++)
            {
                args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
            }
            return _userEmojiStatusCtor.Invoke(args);
        }
        catch
        {
            return null;
        }
    }

    internal static object? CloneUserProfileWithBadge(object profile, long docId)
    {
        try
        {
            Type t = profile.GetType();
            _userProfileCloneMethod ??= t.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _emojiStatusBackingField ??= t.GetField("<EmojiStatus>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_userProfileCloneMethod == null || _emojiStatusBackingField == null) return null;

            object? status = CreateUserEmojiStatus(docId);
            if (status == null) return null;

            object? copy = _userProfileCloneMethod.Invoke(profile, null);
            if (copy == null) return null;

            _emojiStatusBackingField.SetValue(copy, status);
            return copy;
        }
        catch
        {
            return null;
        }
    }

    internal static void ApplyProfileBadges(object profileView, object snapshot)
    {
        try
        {
            if (GetField(profileView, "EmojiStatus") is not Image emojiStatus)
            {
                BadgeStore.Log("ProfileView.EmojiStatus field missing");
                return;
            }

            object? session = GetField(profileView, "session");
            long userId = GetProp(snapshot, "UserId") is long u ? u : 0;
            long chatId = GetProp(snapshot, "ChatId") is long c ? c : 0;
            long entityId = userId > 0 ? userId : chatId;
            if (entityId == 0) return;

            string? title = GetProp(snapshot, "Title") as string;
            if (!string.IsNullOrWhiteSpace(title))
            {
                BadgeStore.RecordName(entityId, title);
            }

            long nativeStatusId = GetProp(snapshot, "EmojiStatusId") is long es ? es : 0;
            List<BadgeInfo> badges = BadgeStore.GetAllBadges(entityId);
            if (badges.Count == 0)
            {
                ToolTip.SetTip(emojiStatus, null);
                var emptyState = GetOrCreateStrip(emojiStatus, "BadgesPlusProfileStrip", 3.0, 4.0);
                emptyState.Clear();
                return;
            }

            BadgeStore.Log($"ProfileView entity={entityId} title={title} native={nativeStatusId} badges={badges.Count} docs={string.Join(',', badges.Select(b => b.DocumentId))} parent={emojiStatus.Parent?.GetType().Name}");

            BadgeInfo? primaryMatch = badges.FirstOrDefault(b => b.DocumentId > 0 && b.DocumentId == nativeStatusId);
            if (primaryMatch != null)
            {
                BadgeRuntime.AttachBadgeInteraction(emojiStatus, primaryMatch, entityId, title, session);
            }
            else
            {
                ToolTip.SetTip(emojiStatus, null);
                FlyoutBase.SetAttachedFlyout(emojiStatus, null);
            }

            bool headerAccented = GetField(profileView, "headerAccented") is true;
            int size = (int)Math.Clamp(Math.Round(emojiStatus.Height > 0 ? emojiStatus.Height : 22.0), 16.0, 26.0);
            var strip = GetOrCreateStrip(emojiStatus, "BadgesPlusProfileStrip", 3.0, 4.0);
            RenderStrip(strip, session, badges, entityId, title, size, skipDocId: nativeStatusId, useWhiteTint: headerAccented, tintHost: profileView as Control);
        }
        catch (Exception ex)
        {
            BadgeStore.Log($"ApplyProfileBadges error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static readonly ConditionalWeakTable<ListBox, object> HookedChatLists = new();
    private static readonly object ChatListMarker = new();

    internal static void AttachChatListBadges(object chatListView)
    {
        try
        {
            if (GetField(chatListView, "Rows") is not ListBox rows) return;
            if (HookedChatLists.TryGetValue(rows, out _)) return;
            HookedChatLists.Add(rows, ChatListMarker);

            object? session = GetField(chatListView, "session");
            rows.ContainerPrepared += (_, e) => ApplyChatRowContainer(e.Container, session);
            rows.ContainerClearing += (_, e) =>
            {
                try
                {
                    foreach (Visual v in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(e.Container))
                    {
                        if (v is StackPanel sp && sp.Name == "BadgesPlusChatListStrip")
                        {
                            sp.IsVisible = false;
                            break;
                        }
                    }
                }
                catch { }
            };
            BadgeStore.Log("Attached ChatListView Rows.ContainerPrepared badge hook");
        }
        catch (Exception ex)
        {
            BadgeStore.Log($"AttachChatListBadges error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void ApplyChatRowContainer(Control container, object? session)
    {
        try
        {
            object? dc = container.DataContext;
            if (dc == null) return;
            object? row = GetProp(dc, "Row") ?? dc;
            long chatId = GetProp(row, "ChatId") is long cid ? cid : 0;
            string? title = GetProp(row, "Title") as string;
            if (chatId == 0 || string.IsNullOrEmpty(title)) return;

            bool isSaved = GetProp(row, "IsSavedMessages") is true || IsSavedMessagesChat(session, chatId);
            List<BadgeInfo> badges = isSaved ? new List<BadgeInfo>(0) : BadgeStore.GetAllBadges(chatId);
            if (badges.Count == 0)
            {
                // Ensure recycled row clears any previous strip
                foreach (Visual v in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(container))
                {
                    if (v is Control c && Strips.TryGetValue(c, out BadgeStripState? st))
                    {
                        st.Clear();
                        break;
                    }
                }
                return;
            }

            BadgeStore.RecordName(chatId, title);
            TextBlock? titleBlock = null;
            foreach (Visual v in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(container))
            {
                if (v is TextBlock tb && string.Equals(tb.Text, title, StringComparison.Ordinal))
                {
                    titleBlock = tb;
                    break;
                }
            }
            if (titleBlock == null) return;

            var strip = GetOrCreateStrip(titleBlock, "BadgesPlusChatListStrip", 2.0, 4.0);
            RenderStrip(strip, session, badges, chatId, title, 14);
        }
        catch { }
    }

    internal static BadgeStripState GetOrCreateStrip(Control anchor, string stripName, double spacing, double marginLeft)
    {
        if (Strips.TryGetValue(anchor, out BadgeStripState? existing))
        {
            return existing;
        }

        var panel = new StackPanel
        {
            Name = stripName,
            Orientation = Orientation.Horizontal,
            Spacing = spacing,
            Margin = new Thickness(marginLeft, 0.0, 0.0, 0.0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };

        var state = new BadgeStripState(panel);
        Strips.Add(anchor, state);

        try
        {
            if (anchor.Parent is StackPanel sp && sp.Orientation == Orientation.Horizontal)
            {
                int idx = sp.Children.IndexOf(anchor);
                if (idx >= 0)
                {
                    sp.Children.Insert(idx + 1, panel);
                }
                else
                {
                    sp.Children.Add(panel);
                }
            }
            else if (anchor is Image && anchor.Parent is Grid imgGrid)
            {
                // ProfileView.EmojiStatus sits inside an Auto-column centered title grid.
                int col = Grid.GetColumn(anchor);
                int row = Grid.GetRow(anchor);
                int insertCol = col + 1;

                while (imgGrid.ColumnDefinitions.Count <= col)
                {
                    imgGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                }

                imgGrid.ColumnDefinitions.Insert(insertCol, new ColumnDefinition(GridLength.Auto));
                foreach (Control child in imgGrid.Children)
                {
                    int c = Grid.GetColumn(child);
                    if (c >= insertCol)
                    {
                        Grid.SetColumn(child, c + 1);
                    }
                    else if (c < insertCol && c + Grid.GetColumnSpan(child) > insertCol)
                    {
                        Grid.SetColumnSpan(child, Grid.GetColumnSpan(child) + 1);
                    }
                }

                Grid.SetColumn(panel, insertCol);
                Grid.SetRow(panel, row);
                imgGrid.Children.Add(panel);
            }
            else if (anchor.Parent is Panel p)
            {
                // Wrap text anchors (ChatHeader Heading, ChatList title, Bubble senderName)
                // in a tight Grid(*, Auto) aligned Left so badges ALWAYS hug the text instead
                // of drifting to the far right edge of a Star column ("по блютузу")!
                int idx = p.Children.IndexOf(anchor);
                if (idx >= 0)
                {
                    var wrapper = new Grid
                    {
                        Name = stripName + "Wrap",
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = anchor.VerticalAlignment,
                        Margin = anchor.Margin,
                    };

                    if (p is Grid)
                    {
                        Grid.SetColumn(wrapper, Grid.GetColumn(anchor));
                        Grid.SetRow(wrapper, Grid.GetRow(anchor));
                        Grid.SetColumnSpan(wrapper, Grid.GetColumnSpan(anchor));
                        Grid.SetRowSpan(wrapper, Grid.GetRowSpan(anchor));
                    }
                    else if (p is DockPanel)
                    {
                        DockPanel.SetDock(wrapper, DockPanel.GetDock(anchor));
                    }

                    p.Children.RemoveAt(idx);

                    anchor.Margin = new Thickness(0);
                    anchor.HorizontalAlignment = HorizontalAlignment.Left;
                    anchor.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(anchor, 0);
                    Grid.SetRow(anchor, 0);
                    Grid.SetColumnSpan(anchor, 1);
                    Grid.SetRowSpan(anchor, 1);

                    Grid.SetColumn(panel, 1);
                    Grid.SetRow(panel, 0);
                    panel.VerticalAlignment = VerticalAlignment.Center;

                    wrapper.Children.Add(anchor);
                    wrapper.Children.Add(panel);
                    p.Children.Insert(idx, wrapper);
                }
                else
                {
                    p.Children.Add(panel);
                }
            }
        }
        catch { }

        return state;
    }

    private sealed record BadgeCtx(long EntityId, string? Name, object? Session);

    private static readonly ConditionalWeakTable<Control, BadgeInfo> BoundBadgeInfo = new();
    private static readonly ConditionalWeakTable<Control, BadgeCtx> BoundBadgeCtx = new();
    private static readonly ConditionalWeakTable<Control, object> BoundClickHandler = new();
    private static readonly object ClickMarker = new();
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    internal static void AttachBadgeInteraction(Control target, BadgeInfo badge, long entityId, string? displayName, object? session)
    {
        string desc = BadgeStore.FormatDescription(badge, entityId, displayName);
        string tipText = string.IsNullOrEmpty(badge.Title) ? desc : (string.IsNullOrEmpty(desc) ? badge.Title : $"{badge.Title} — {desc}");
        ToolTip.SetTip(target, tipText);
        target.Cursor = HandCursor;

        BoundBadgeInfo.AddOrUpdate(target, badge);
        BoundBadgeCtx.AddOrUpdate(target, new BadgeCtx(entityId, displayName, session));

        if (!BoundClickHandler.TryGetValue(target, out _))
        {
            BoundClickHandler.Add(target, ClickMarker);
            target.PointerReleased += (_, e) =>
            {
                try
                {
                    if (!BoundBadgeInfo.TryGetValue(target, out BadgeInfo? b)) return;
                    if (!BoundBadgeCtx.TryGetValue(target, out BadgeCtx? ctx)) return;
                    e.Handled = true;
                    Flyout flyout = BuildBadgeFlyout(b, ctx.EntityId, ctx.Name, ctx.Session);
                    FlyoutBase.SetAttachedFlyout(target, flyout);
                    FlyoutBase.ShowAttachedFlyout(target);
                }
                catch { }
            };
        }
    }

    private static Flyout BuildBadgeFlyout(BadgeInfo badge, long entityId, string? displayName, object? session)
    {
        string desc = BadgeStore.FormatDescription(badge, entityId, displayName);
        string sourceLabel = BadgeStore.SourceLabel(badge.Source);
        bool hasDistinctTitle = !string.IsNullOrWhiteSpace(badge.Title)
            && !string.Equals(badge.Title.Trim(), sourceLabel, StringComparison.OrdinalIgnoreCase);

        Control icon = badge.DocumentId > 0
            ? CreateEmojiImage(session, badge.DocumentId, 28)
            : CreateVibeGemIcon(badge, 28);

        var pillBg = ParseBrush(badge.ColorHex, SourceAccentColor(badge.Source));
        var pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(46, pillBg.Color.R, pillBg.Color.G, pillBg.Color.B)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = sourceLabel,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = pillBg,
            },
        };

        var textStack = new StackPanel
        {
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (hasDistinctTitle)
        {
            textStack.Children.Add(new TextBlock
            {
                Text = badge.Title.Trim(),
                FontSize = 13.5,
                FontWeight = FontWeight.Bold,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 220,
            });
        }

        textStack.Children.Add(pill);

        if (!string.IsNullOrWhiteSpace(desc))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12,
                Opacity = 0.88,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 220,
                Margin = new Thickness(0, 1, 0, 0),
            });
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, textStack },
        };

        var flyout = new Flyout
        {
            Placement = PlacementMode.Bottom,
            Content = row,
        };

        flyout.Opened += (_, _) =>
        {
            try
            {
                if (row.Parent is FlyoutPresenter fp)
                {
                    fp.Padding = new Thickness(10, 8);
                    fp.MinWidth = 0;
                    fp.MinHeight = 0;
                    fp.MaxWidth = 280;
                    fp.CornerRadius = new CornerRadius(12);
                    fp.HorizontalContentAlignment = HorizontalAlignment.Left;
                    fp.VerticalContentAlignment = VerticalAlignment.Center;
                }
            }
            catch { }
        };

        return flyout;
    }

    private static Color SourceAccentColor(BadgeSource source) => source switch
    {
        BadgeSource.Opexgram => Color.FromRgb(42, 171, 238),
        BadgeSource.ExteraGram => Color.FromRgb(249, 115, 22),
        BadgeSource.ExDesktop => Color.FromRgb(56, 189, 248),
        BadgeSource.VibeGram => Color.FromRgb(108, 92, 231),
        BadgeSource.AstraGram => Color.FromRgb(139, 92, 246),
        BadgeSource.PixelGram => Color.FromRgb(244, 63, 94),
        BadgeSource.VisualGram => Color.FromRgb(16, 185, 129),
        BadgeSource.Cherrygram => Color.FromRgb(225, 29, 72),
        _ => Color.FromRgb(108, 92, 231),
    };

    private static SolidColorBrush ParseBrush(string? hex, Color fallback)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out Color parsed))
        {
            return new SolidColorBrush(parsed);
        }
        return new SolidColorBrush(fallback);
    }

    private static Control CreateEmojiImage(object? session, long docId, int size)
    {
        var img = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
        _ = BadgeIconLoader.AttachBadge(session, img, docId, size);
        return img;
    }

    private static readonly Geometry StarGemGeometry = Geometry.Parse(
        "M12,2 L14.8,8.5 L22,9.2 L16.5,14 L18.2,21 L12,17.2 L5.8,21 L7.5,14 L2,9.2 L9.2,8.5 Z");

    private static Control CreateVibeGemIcon(BadgeInfo badge, int size)
    {
        Color c1 = Color.TryParse(badge.ColorHex, out Color p1) ? p1 : Color.FromRgb(108, 92, 231);
        Color c2 = Color.TryParse(badge.Color2Hex, out Color p2) ? p2 : Color.FromRgb(162, 155, 254);

        var grad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(c1, 0.0),
                new GradientStop(c2, 1.0),
            },
        };

        double iconSize = Math.Max(10.0, Math.Round(size * 0.62));
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.34),
            Background = grad,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new PathIcon
            {
                Width = iconSize,
                Height = iconSize,
                Data = StarGemGeometry,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    internal static void RenderStrip(
        BadgeStripState state,
        object? session,
        IReadOnlyList<BadgeInfo> badges,
        long entityId,
        string? displayName,
        int iconSize,
        long skipDocId = 0,
        bool useWhiteTint = false,
        Control? tintHost = null)
    {
        if (badges.Count == 0)
        {
            state.Clear();
            return;
        }

        var toShow = new List<BadgeInfo>(badges.Count);
        foreach (BadgeInfo b in badges)
        {
            if (skipDocId > 0 && b.DocumentId > 0 && b.DocumentId == skipDocId) continue;
            toShow.Add(b);
        }

        if (toShow.Count == 0)
        {
            state.Clear();
            return;
        }

        string nextKey = $"{entityId}:{iconSize}:{skipDocId}:{useWhiteTint}:{string.Join(',', toShow.Select(b => b.DocumentId > 0 ? b.DocumentId.ToString() : b.BadgeKey))}";
        if (state.Key == nextKey && state.Panel.IsVisible)
        {
            return;
        }

        state.Clear();
        state.Key = nextKey;

        foreach (BadgeInfo b in toShow)
        {
            Control control;
            if (b.DocumentId > 0)
            {
                var img = new Image
                {
                    Width = iconSize,
                    Height = iconSize,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsVisible = false,
                };
                RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
                state.Subs.Add(BadgeIconLoader.AttachBadge(session, img, b.DocumentId, iconSize, useWhiteTint, tintHost));
                control = img;
            }
            else
            {
                control = CreateVibeGemIcon(b, iconSize);
            }

            AttachBadgeInteraction(control, b, entityId, displayName, session);
            state.Panel.Children.Add(control);
        }

        state.Panel.IsVisible = true;
    }
}

public static class AcceptPatch
{
    public static void OnPostfix(object self)
    {
        try
        {
            BadgeStore.EnsureStarted();
            BadgeRuntime.RecordUserObject(self);
        }
        catch { }
    }
}

public static class ProjectProfileUserPatch
{
    public static void OnPostfix(object user, ref object? __result)
    {
        try
        {
            BadgeStore.EnsureStarted();
            BadgeRuntime.RecordUserObject(user);
            if (__result == null) return;

            if (BadgeRuntime.GetProp(__result, "Id") is not long uid || uid <= 0) return;
            List<BadgeInfo> badges = BadgeStore.GetAllBadges(uid);
            if (badges.Count == 0) return;

            // Only replace EmojiStatus if the user has no native Telegram status;
            // extra badges (or all badges if native status exists) render via the UI strips!
            if (BadgeRuntime.GetProp(__result, "EmojiStatus") == null)
            {
                BadgeInfo? firstDocBadge = badges.FirstOrDefault(b => b.DocumentId > 0);
                if (firstDocBadge != null)
                {
                    object? updated = BadgeRuntime.CloneUserProfileWithBadge(__result, firstDocBadge.DocumentId);
                    if (updated != null)
                    {
                        __result = updated;
                    }
                }
            }
        }
        catch { }
    }
}

public static class ActiveEmojiStatusPatch
{
    public static void OnPostfix(object __instance, ref long __result)
    {
        try
        {
            BadgeStore.EnsureStarted();
            if (__result != 0) return;

            long id = 0;
            object? user = BadgeRuntime.GetField(__instance, "_user");
            if (user != null && BadgeRuntime.GetProp(user, "Id") is long u && u > 0)
            {
                id = u;
            }
            else if (BadgeRuntime.GetField(__instance, "_cachedUser") is object cu && BadgeRuntime.GetProp(cu, "UserId") is long cuid && cuid > 0)
            {
                id = cuid;
            }
            else if (BadgeRuntime.GetField(__instance, "_chat") is object ch && BadgeRuntime.GetProp(ch, "Id") is long cid && cid != 0)
            {
                id = cid;
            }

            if (id == 0) return;
            List<BadgeInfo> badges = BadgeStore.GetAllBadges(id);
            BadgeInfo? firstDocBadge = badges.FirstOrDefault(b => b.DocumentId > 0);
            if (firstDocBadge != null)
            {
                __result = firstDocBadge.DocumentId;
            }
        }
        catch { }
    }
}

public static class ProfileViewCoverPatch
{
    public static void OnPostfix(object __instance, object value)
    {
        try
        {
            BadgeStore.EnsureStarted();
            if (value == null) return;
            BadgeRuntime.ApplyProfileBadges(__instance, value);
        }
        catch { }
    }
}

public static class ProfileViewEmojiPatch
{
    public static void OnPostfix(object __instance, long id)
    {
        try
        {
            BadgeStore.EnsureStarted();
            object? snapshot = BadgeRuntime.GetField(__instance, "snapshot");
            if (snapshot == null) return;
            BadgeRuntime.ApplyProfileBadges(__instance, snapshot);
        }
        catch { }
    }
}

public static class ChatListFoldersPatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            BadgeStore.EnsureStarted();
            BadgeRuntime.AttachChatListBadges(__instance);
        }
        catch { }
    }
}

public static class ChatHeaderUpdatePatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            BadgeStore.EnsureStarted();
            object? controls = BadgeRuntime.GetField(__instance, "_controls");
            if (controls == null) return;
            if (BadgeRuntime.GetProp(controls, "Heading") is not TextBlock heading) return;

            object? session = BadgeRuntime.GetField(__instance, "_session");
            Delegate? getActiveKey = BadgeRuntime.GetField(__instance, "_getActiveKey") as Delegate;
            object? keyObj = getActiveKey?.DynamicInvoke();
            if (keyObj == null)
            {
                var empty = BadgeRuntime.GetOrCreateStrip(heading, "BadgesPlusHeaderStrip", 2.0, 4.0);
                empty.Clear();
                return;
            }

            long chatId = BadgeRuntime.GetProp(keyObj, "ChatId") is long cid ? cid : 0;
            if (chatId == 0) return;

            var strip = BadgeRuntime.GetOrCreateStrip(heading, "BadgesPlusHeaderStrip", 2.0, 4.0);
            if (BadgeRuntime.IsSavedMessagesChat(session, chatId))
            {
                strip.Clear();
                return;
            }

            List<BadgeInfo> badges = BadgeStore.GetAllBadges(chatId);
            string? title = heading.Text;
            BadgeRuntime.RenderStrip(strip, session, badges, chatId, title, 16);
        }
        catch { }
    }
}

public static class BubbleSenderBadgePatch
{
    public static void OnPostfix(object __instance)
    {
        try
        {
            BadgeStore.EnsureStarted();
            if (BadgeRuntime.GetField(__instance, "senderNameText") is not TextBlock senderText) return;

            object? row = BadgeRuntime.GetField(__instance, "row");
            object? item = BadgeRuntime.GetProp(row, "Item");
            if (item == null)
            {
                var empty = BadgeRuntime.GetOrCreateStrip(senderText, "BadgesPlusSenderStrip", 2.0, 4.0);
                empty.Clear();
                return;
            }

            long senderId = 0;
            object? senderIdObj = BadgeRuntime.GetProp(item, "SenderId");
            if (senderIdObj is ValueTuple<bool, long> st && st.Item2 != 0)
            {
                senderId = st.Item2;
            }

            if (senderId == 0)
            {
                var empty = BadgeRuntime.GetOrCreateStrip(senderText, "BadgesPlusSenderStrip", 2.0, 4.0);
                empty.Clear();
                return;
            }

            string? senderName = BadgeRuntime.GetProp(item, "Sender") as string;
            if (!string.IsNullOrWhiteSpace(senderName))
            {
                BadgeStore.RecordName(senderId, senderName);
            }

            object? view = BadgeRuntime.GetField(__instance, "owner");
            object? session = BadgeRuntime.GetField(view, "session");
            List<BadgeInfo> badges = BadgeStore.GetAllBadges(senderId);

            var strip = BadgeRuntime.GetOrCreateStrip(senderText, "BadgesPlusSenderStrip", 2.0, 4.0);
            BadgeRuntime.RenderStrip(strip, session, badges, senderId, senderName, 14);
        }
        catch { }
    }
}
