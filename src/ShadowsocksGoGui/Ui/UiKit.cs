using System;
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using ShadowsocksGoGui.Localization;

namespace ShadowsocksGoGui.Ui;

public static class UiKit
{
    public static readonly Avalonia.Input.Cursor HandCursor = new(Avalonia.Input.StandardCursorType.Hand);
    public static readonly Avalonia.Input.Cursor HelpCursor = new(Avalonia.Input.StandardCursorType.Help);
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Menlo, monospace");

    private static readonly ConcurrentDictionary<string, IBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    // Pre-allocated immutable brushes for light & dark themes (zero per-control brush allocations)
    private static readonly IBrush DarkTextBrush = new ImmutableSolidColorBrush(Color.Parse("#E5E7EB"));
    private static readonly IBrush LightTextBrush = new ImmutableSolidColorBrush(Color.Parse("#111827"));
    private static readonly IBrush DarkSecondaryBrush = new ImmutableSolidColorBrush(Color.Parse("#9CA3AF"));
    private static readonly IBrush LightSecondaryBrush = new ImmutableSolidColorBrush(Color.Parse("#6B7280"));
    private static readonly IBrush DarkBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#2A2F39"));
    private static readonly IBrush LightBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#E3E6EB"));
    private static readonly IBrush DarkAccentBrush = new ImmutableSolidColorBrush(Color.Parse("#4F8DF7"));
    private static readonly IBrush LightAccentBrush = new ImmutableSolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush DarkDangerBrush = new ImmutableSolidColorBrush(Color.Parse("#F87171"));
    private static readonly IBrush LightDangerBrush = new ImmutableSolidColorBrush(Color.Parse("#DC2626"));
    private static readonly IBrush DarkWarningBrush = new ImmutableSolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly IBrush LightWarningBrush = new ImmutableSolidColorBrush(Color.Parse("#D97706"));
    private static readonly IBrush DarkSuccessBrush = new ImmutableSolidColorBrush(Color.Parse("#4ADE80"));
    private static readonly IBrush LightSuccessBrush = new ImmutableSolidColorBrush(Color.Parse("#16A34A"));
    private static readonly IBrush DarkCardBgBrush = new ImmutableSolidColorBrush(Color.Parse("#191C22"));
    private static readonly IBrush LightCardBgBrush = new ImmutableSolidColorBrush(Colors.White);
    private static readonly IBrush DarkSubtleBgBrush = new ImmutableSolidColorBrush(Color.Parse("#20242C"));
    private static readonly IBrush LightSubtleBgBrush = new ImmutableSolidColorBrush(Color.Parse("#F7F8FA"));
    private static readonly IBrush DarkItemBgBrush = new ImmutableSolidColorBrush(Color.Parse("#1E222A"));
    private static readonly IBrush LightItemBgBrush = new ImmutableSolidColorBrush(Color.Parse("#FBFCFD"));
    private static readonly IBrush DarkModifiedBgBrush = new ImmutableSolidColorBrush(Color.Parse("#2B2312"));
    private static readonly IBrush LightModifiedBgBrush = new ImmutableSolidColorBrush(Color.Parse("#FFFBEB"));
    private static readonly IBrush DarkWarnBannerBgBrush = new ImmutableSolidColorBrush(Color.Parse("#3B2F12"));
    private static readonly IBrush LightWarnBannerBgBrush = new ImmutableSolidColorBrush(Color.Parse("#FEF3C7"));
    private static readonly IBrush DarkWarnBannerBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#B45309"));
    private static readonly IBrush LightWarnBannerBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush DarkWarnBannerTitleBrush = new ImmutableSolidColorBrush(Color.Parse("#FCD34D"));
    private static readonly IBrush LightWarnBannerTitleBrush = new ImmutableSolidColorBrush(Color.Parse("#92400E"));
    private static readonly IBrush DarkWarnBannerDetailBrush = new ImmutableSolidColorBrush(Color.Parse("#FDE68A"));
    private static readonly IBrush LightWarnBannerDetailBrush = new ImmutableSolidColorBrush(Color.Parse("#78350F"));
    private static readonly IBrush DarkErrBannerBgBrush = new ImmutableSolidColorBrush(Color.Parse("#3B1619"));
    private static readonly IBrush LightErrBannerBgBrush = new ImmutableSolidColorBrush(Color.Parse("#FEE2E2"));
    private static readonly IBrush DarkErrBannerBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#B91C1C"));
    private static readonly IBrush LightErrBannerBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#EF4444"));
    private static readonly IBrush DarkErrBannerTitleBrush = new ImmutableSolidColorBrush(Color.Parse("#FCA5A5"));
    private static readonly IBrush LightErrBannerTitleBrush = new ImmutableSolidColorBrush(Color.Parse("#991B1B"));
    private static readonly IBrush DarkErrBannerDetailBrush = new ImmutableSolidColorBrush(Color.Parse("#FECACA"));
    private static readonly IBrush LightErrBannerDetailBrush = new ImmutableSolidColorBrush(Color.Parse("#7F1D1D"));
    private static readonly IBrush DarkLogBgBrush = new ImmutableSolidColorBrush(Color.Parse("#12151B"));
    private static readonly IBrush LightLogBgBrush = new ImmutableSolidColorBrush(Color.Parse("#F9FAFB"));
    private static readonly IBrush DarkDiffCardBgBrush = new ImmutableSolidColorBrush(Color.Parse("#1F242D"));
    private static readonly IBrush LightDiffCardBgBrush = new ImmutableSolidColorBrush(Color.Parse("#F8FAFC"));
    private static readonly IBrush DarkDiffRemovedBrush = new ImmutableSolidColorBrush(Color.Parse("#F87171"));
    private static readonly IBrush LightDiffRemovedBrush = new ImmutableSolidColorBrush(Color.Parse("#B91C1C"));
    private static readonly IBrush DarkDiffAddedBrush = new ImmutableSolidColorBrush(Color.Parse("#4ADE80"));
    private static readonly IBrush LightDiffAddedBrush = new ImmutableSolidColorBrush(Color.Parse("#15803D"));
    private static readonly IBrush DarkInstalledBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#24533A"));
    private static readonly IBrush LightInstalledBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#BBF7D0"));
    private static readonly IBrush DarkGuiLogBrush = new ImmutableSolidColorBrush(Color.Parse("#60A5FA"));

    public static readonly IBrush AmberBorderBrush = new ImmutableSolidColorBrush(Color.Parse("#F59E0B"));
    public static readonly IBrush DangerSolidBrush = LightDangerBrush;
    public static readonly IBrush WarningSolidBrush = LightWarningBrush;
    public static readonly IBrush SuccessSolidBrush = LightSuccessBrush;

    public static string L(string key) => Loc.T(key);
    public static string F(string key, params object?[] args) => Loc.F(key, args);

    public static bool IsDark =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static IBrush TextBrush => IsDark ? DarkTextBrush : LightTextBrush;
    public static IBrush SecondaryBrush => IsDark ? DarkSecondaryBrush : LightSecondaryBrush;
    public static IBrush BorderBrush => IsDark ? DarkBorderBrush : LightBorderBrush;
    public static IBrush AccentBrush => IsDark ? DarkAccentBrush : LightAccentBrush;
    public static IBrush DangerBrush => IsDark ? DarkDangerBrush : LightDangerBrush;
    public static IBrush WarningBrush => IsDark ? DarkWarningBrush : LightWarningBrush;
    public static IBrush SuccessBrush => IsDark ? DarkSuccessBrush : LightSuccessBrush;
    public static IBrush CardBgBrush => IsDark ? DarkCardBgBrush : LightCardBgBrush;
    public static IBrush SubtleBgBrush => IsDark ? DarkSubtleBgBrush : LightSubtleBgBrush;
    public static IBrush ItemBgBrush => IsDark ? DarkItemBgBrush : LightItemBgBrush;
    public static IBrush ModifiedBgBrush => IsDark ? DarkModifiedBgBrush : LightModifiedBgBrush;
    public static IBrush WarnBannerBgBrush => IsDark ? DarkWarnBannerBgBrush : LightWarnBannerBgBrush;
    public static IBrush WarnBannerBorderBrush => IsDark ? DarkWarnBannerBorderBrush : LightWarnBannerBorderBrush;
    public static IBrush WarnBannerTitleBrush => IsDark ? DarkWarnBannerTitleBrush : LightWarnBannerTitleBrush;
    public static IBrush WarnBannerDetailBrush => IsDark ? DarkWarnBannerDetailBrush : LightWarnBannerDetailBrush;
    public static IBrush ErrBannerBgBrush => IsDark ? DarkErrBannerBgBrush : LightErrBannerBgBrush;
    public static IBrush ErrBannerBorderBrush => IsDark ? DarkErrBannerBorderBrush : LightErrBannerBorderBrush;
    public static IBrush ErrBannerTitleBrush => IsDark ? DarkErrBannerTitleBrush : LightErrBannerTitleBrush;
    public static IBrush ErrBannerDetailBrush => IsDark ? DarkErrBannerDetailBrush : LightErrBannerDetailBrush;
    public static IBrush LogBgBrush => IsDark ? DarkLogBgBrush : LightLogBgBrush;
    public static IBrush GuiLogBrush => IsDark ? DarkGuiLogBrush : LightAccentBrush;
    public static IBrush DiffCardBgBrush => IsDark ? DarkDiffCardBgBrush : LightDiffCardBgBrush;
    public static IBrush DiffRemovedBrush => IsDark ? DarkDiffRemovedBrush : LightDiffRemovedBrush;
    public static IBrush DiffAddedBrush => IsDark ? DarkDiffAddedBrush : LightDiffAddedBrush;
    public static IBrush InstalledBorderBrush => IsDark ? DarkInstalledBorderBrush : LightInstalledBorderBrush;

    public static string SecondaryColorHex => IsDark ? "#9CA3AF" : "#6B7280";

    public static IBrush Brush(string colorHex) =>
        BrushCache.GetOrAdd(colorHex, static hex => new ImmutableSolidColorBrush(Color.Parse(hex)));

    public static TextBlock Text(string text, string? classes = null, double? size = null, bool wrap = false)
    {
        var tb = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        if (classes is not null)
            tb.Classes.Add(classes);
        if (size is not null)
            tb.FontSize = size.Value;
        if (wrap)
            tb.TextWrapping = TextWrapping.Wrap;
        return tb;
    }

    public static TextBlock Key(string key, string? classes = null, bool wrap = true) =>
        Text(L(key), classes, wrap: wrap);

    public static TextBlock Caption(string text) => Text(text, "caption", wrap: true);

    public static Button Button(string key, Action click, string? classes = null, bool enabled = true)
    {
        var b = new Button { Content = L(key), IsEnabled = enabled };
        if (classes is not null)
            b.Classes.Add(classes);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button RawButton(string text, Action click, string? classes = null, bool enabled = true)
    {
        var b = new Button { Content = text, IsEnabled = enabled };
        if (classes is not null)
            b.Classes.Add(classes);
        b.Click += (_, _) => click();
        return b;
    }

    public static Border Card(Control child, string? extraClass = null, double pad = 18)
    {
        var border = new Border { Child = child, Padding = new Thickness(pad), Margin = new Thickness(0, 0, 0, 12) };
        border.Classes.Add("card");
        if (extraClass is not null)
            border.Classes.Add(extraClass);
        return border;
    }

    public static Border Soft(Control child, double pad = 12)
    {
        var border = new Border { Child = child, Padding = new Thickness(pad), Margin = new Thickness(0, 0, 0, 8) };
        border.Classes.Add("soft");
        return border;
    }

    public static Control Separator() => new Border { Height = 1, Margin = new Thickness(0, 10), Background = BorderBrush };

    public static StackPanel Stack(double spacing = 8, params Control[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children)
            panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Row(double spacing = 8, params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children)
            panel.Children.Add(child);
        return panel;
    }

    public static Control PageHeader(string titleKey, string subtitleKey)
    {
        return new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 16),
            Children =
            {
                Key(titleKey, "pageTitle", wrap: true),
                Key(subtitleKey, "pageSubtitle"),
            },
        };
    }

    public static Control SectionHeader(string? titleKey, string? descKey = null)
    {
        var panel = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 10) };
        if (titleKey is not null)
            panel.Children.Add(Key(titleKey, "sectionTitle", wrap: true));
        if (descKey is not null)
            panel.Children.Add(Key(descKey, "caption"));
        return panel;
    }

    public static Control HelpIcon(string help)
    {
        var tb = new TextBlock
        {
            Text = "?",
            FontSize = 11,
            Width = 16,
            Height = 16,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = SecondaryBrush,
            Cursor = HelpCursor,
            Margin = new Thickness(6, 0, 0, 0),
        };
        ToolTip.SetTip(tb, help);
        return tb;
    }

    public static Control FieldPanel(string label, Control editor, string help, bool required, bool inlineHelp, bool fullWidth = false, Control? statusBadge = null)
    {
        var labelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        var lbl = Text(label, "fieldLabel", wrap: true);
        labelRow.Children.Add(lbl);
        if (required)
            labelRow.Children.Add(new TextBlock
            {
                Text = " *",
                Foreground = DangerSolidBrush,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            });
        if (!string.IsNullOrEmpty(help))
            labelRow.Children.Add(HelpIcon(help));
        if (statusBadge is not null)
        {
            statusBadge.Margin = new Thickness(6, 0, 0, 0);
            statusBadge.VerticalAlignment = VerticalAlignment.Center;
            labelRow.Children.Add(statusBadge);
        }

        var panel = new StackPanel { Spacing = 5, Margin = new Thickness(0, 0, 0, fullWidth ? 4 : 0) };
        panel.Children.Add(labelRow);
        panel.Children.Add(editor);
        if (inlineHelp && !string.IsNullOrEmpty(help))
            panel.Children.Add(Text(help, "caption", wrap: true));
        return panel;
    }

    public static void SetTip(Control control, string text)
    {
        if (!string.IsNullOrEmpty(text))
            ToolTip.SetTip(control, text);
    }

    public static Border Chip(string text, Action? remove = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(Text(text, size: 12));
        if (remove is not null)
        {
            var close = new Button { Content = "✕", Classes = { "chipClose" }, VerticalAlignment = VerticalAlignment.Center };
            close.Click += (_, _) => remove();
            content.Children.Add(close);
        }
        var border = new Border { Child = content, Margin = new Thickness(0, 2, 4, 2) };
        border.Classes.Add("chip");
        return border;
    }

    public static TextBlock Link(string text, Action click)
    {
        var tb = Text(text, null, size: 12);
        tb.Foreground = AccentBrush;
        tb.Cursor = HandCursor;
        tb.PointerPressed += (_, _) => click();
        return tb;
    }

    public static TextBlock Badge(string text, string colorHex)
    {
        var tb = Text(text, null, size: 11.5);
        tb.Foreground = Brush(colorHex);
        return tb;
    }

    public static TextBlock Badge(string text, IBrush foreground)
    {
        var tb = Text(text, null, size: 11.5);
        tb.Foreground = foreground;
        return tb;
    }

    public static Control KV(string label, string value, bool mono = false)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 16, 8) };
        panel.Children.Add(Text(label, "caption"));
        var v = Text(value, mono ? "mono" : null, size: 13, wrap: true);
        v.FontWeight = FontWeight.SemiBold;
        panel.Children.Add(v);
        return panel;
    }

    public static Control Empty(string key)
    {
        var tb = Key(key, "caption", wrap: true);
        tb.Margin = new Thickness(0, 6);
        tb.Foreground = SecondaryBrush;
        return tb;
    }
}
