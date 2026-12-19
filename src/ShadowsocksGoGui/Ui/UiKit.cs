using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ShadowsocksGoGui.Localization;

namespace ShadowsocksGoGui.Ui;

public static class UiKit
{
    public static readonly Avalonia.Input.Cursor HandCursor = new(Avalonia.Input.StandardCursorType.Hand);
    public static readonly Avalonia.Input.Cursor HelpCursor = new(Avalonia.Input.StandardCursorType.Help);

    public static string L(string key) => Loc.T(key);
    public static string F(string key, params object?[] args) => Loc.F(key, args);

    public static bool IsDark =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static Color BgColor => IsDark ? Color.Parse("#0F1115") : Color.Parse("#F3F4F6");
    public static Color CardColor => IsDark ? Color.Parse("#191C22") : Colors.White;
    public static Color TextColor => IsDark ? Color.Parse("#E5E7EB") : Color.Parse("#111827");
    public static Color SecondaryColor => IsDark ? Color.Parse("#9CA3AF") : Color.Parse("#6B7280");
    public static string SecondaryColorHex => IsDark ? "#9CA3AF" : "#6B7280";
    public static Color BorderColor => IsDark ? Color.Parse("#2A2F39") : Color.Parse("#E3E6EB");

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

    public static Control Separator() => new Border { Height = 1, Margin = new Thickness(0, 10), Background = new SolidColorBrush(BorderColor) };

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
            Foreground = new SolidColorBrush(SecondaryColor),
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
                Foreground = new SolidColorBrush(Color.Parse("#DC2626")),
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
        tb.Foreground = new SolidColorBrush(Color.Parse(IsDark ? "#4F8DF7" : "#2563EB"));
        tb.Cursor = HandCursor;
        tb.PointerPressed += (_, _) => click();
        return tb;
    }

    public static TextBlock Badge(string text, string colorHex)
    {
        var tb = Text(text, null, size: 11.5);
        tb.Foreground = new SolidColorBrush(Color.Parse(colorHex));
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
        tb.Foreground = new SolidColorBrush(SecondaryColor);
        return tb;
    }
}
