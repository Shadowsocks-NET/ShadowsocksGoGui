using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>Small modal dialogs built in code so every label can follow the current UI language.</summary>
public static class Dialogs
{
    private static Window BuildWindow(string title, Control content, double width = 440, double height = 320, bool canResize = false)
    {
        var dark = UiKit.IsDark;
        var win = new Window
        {
            Title = title,
            Width = width,
            CanResize = canResize,
            CanMinimize = false,
            CanMaximize = canResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(dark ? Color.Parse("#191C22") : Colors.White),
            Content = new Border
            {
                Padding = new Thickness(22),
                Child = content,
            },
        };
        if (canResize)
        {
            win.Height = height;
        }
        else
        {
            win.SizeToContent = SizeToContent.Height;
            win.MinWidth = width;
            win.MaxWidth = width;
            win.MaxHeight = 760;
        }
        return win;
    }

    private static StackPanel DialogBody(string title, string? subtitle, params Control[] rest)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(UiKit.Text(title, null, size: 18));
        if (!string.IsNullOrEmpty(subtitle))
            panel.Children.Add(UiKit.Text(subtitle, "caption", wrap: true));
        foreach (var c in rest)
            panel.Children.Add(c);
        return panel;
    }

    private static TextBlock ErrorLabel()
    {
        var tb = UiKit.Text("", "caption", wrap: true);
        tb.Foreground = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#F87171" : "#DC2626"));
        tb.IsVisible = false;
        return tb;
    }

    private static void ShowFieldError(TextBox box, TextBlock error, string message)
    {
        FormBuilder.MarkError(box);
        error.Text = message;
        error.IsVisible = true;
        box.Focus();
    }

    private static void BindClearError(TextBox box, TextBlock error)
    {
        box.TextChanged += (_, _) =>
        {
            if (!error.IsVisible)
                return;
            FormBuilder.ClearError(box);
            error.Text = "";
            error.IsVisible = false;
        };
    }

    private static void FocusOnOpen(TextBox box, bool selectAll = false)
    {
        box.AttachedToVisualTree += (_, _) =>
        {
            box.Focus();
            if (selectAll && !string.IsNullOrEmpty(box.Text))
                box.SelectAll();
        };
    }

    private static StackPanel ButtonRow(Window win, Func<bool>? validate, Action onOk, string okKey = "ui.ok")
    {
        var cancel = new Button { Content = Loc.T("ui.cancel"), Classes = { "ghost" }, IsCancel = true, MinWidth = 88 };
        cancel.Click += (_, _) => win.Close();
        var ok = new Button { Content = Loc.T(okKey), Classes = { "primary" }, IsDefault = true, MinWidth = 96 };
        ok.Click += (_, _) =>
        {
            if (validate is not null && !validate())
                return;
            onOk();
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        return row;
    }

    public static async Task<string?> PromptAsync(
        Window? owner, string title, string label, string initial = "", string? placeholder = null, bool allowEmpty = false)
    {
        if (owner is null)
            return null;
        var box = new TextBox { Text = initial, PlaceholderText = placeholder ?? "", Classes = { "field" } };
        var error = ErrorLabel();
        BindClearError(box, error);
        var content = DialogBody(title, null, UiKit.Text(label, "fieldLabel"), box, error);
        var result = "";
        var win = BuildWindow(title, content, 440, 240);
        var row = ButtonRow(win, () =>
        {
            if (!allowEmpty && string.IsNullOrWhiteSpace(box.Text))
            {
                ShowFieldError(box, error, Loc.T("dialog.nameRequired"));
                return false;
            }
            return true;
        }, () =>
        {
            result = (box.Text ?? "").Trim();
            win.Close(true);
        });
        content.Children.Add(row);
        FocusOnOpen(box, selectAll: true);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true ? result : null;
    }

    public static async Task<bool> ConfirmAsync(Window? owner, string title, string message, string okKey = "ui.delete")
    {
        if (owner is null)
            return false;
        var content = DialogBody(title, message);
        var win = BuildWindow(title, content, 420, 220);
        var row = ButtonRow(win, null, () => win.Close(true), okKey);
        content.Children.Add(row);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true;
    }

    public static async Task<(string Name, ProfileTemplate Template)?> NewProfileAsync(Window? owner)
    {
        if (owner is null)
            return null;
        var defaultName = ProfileStore.UniqueName("my-profile");
        var name = new TextBox { Text = defaultName, PlaceholderText = "my-profile", Classes = { "field" } };
        var error = ErrorLabel();
        BindClearError(name, error);
        var options = new[]
        {
            (ProfileTemplate.Socks5Proxy, "profiles.template.socks5", "profiles.template.socks5.desc"),
            (ProfileTemplate.ShadowsocksClient, "profiles.template.client", "profiles.template.client.desc"),
            (ProfileTemplate.ShadowsocksServer, "profiles.template.server", "profiles.template.server.desc"),
        };
        var radios = new StackPanel { Spacing = 10 };
        var buttons = new List<RadioButton>();
        foreach (var (template, titleKey, descKey) in options)
        {
            var radio = new RadioButton
            {
                GroupName = "tpl",
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        UiKit.Key(titleKey, null, wrap: true),
                        UiKit.Key(descKey, "caption"),
                    },
                },
            };
            radio.Tag = template;
            radios.Children.Add(radio);
            buttons.Add(radio);
        }
        buttons[0].IsChecked = true;

        var content = DialogBody(Loc.T("dialog.newProfile"), null,
            UiKit.Text(Loc.T("profiles.nameLabel"), "fieldLabel"), name, error,
            UiKit.Text(Loc.T("profiles.template"), "fieldLabel"), radios);
        var win = BuildWindow(Loc.T("dialog.newProfile"), content, 480, 420);
        string? createdName = null;
        var chosen = ProfileTemplate.Socks5Proxy;
        var row = ButtonRow(win, () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                ShowFieldError(name, error, Loc.T("dialog.nameRequired"));
                return false;
            }
            return true;
        }, () =>
        {
            createdName = (name.Text ?? "").Trim();
            foreach (var b in buttons)
                if (b.IsChecked == true)
                    chosen = (ProfileTemplate)b.Tag!;
            win.Close(true);
        }, "ui.create");
        content.Children.Add(row);
        FocusOnOpen(name, selectAll: true);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true && createdName is not null ? (createdName, chosen) : null;
    }

    public static async Task<(string Name, string Url)?> SubscriptionAsync(Window? owner, string titleKey, string name = "", string url = "")
    {
        if (owner is null)
            return null;
        var nameBox = new TextBox { Text = name, Classes = { "field" }, PlaceholderText = "My subscription" };
        var urlBox = new TextBox { Text = url, Classes = { "field" }, PlaceholderText = Loc.T("subs.urlPlaceholder") };
        var error = ErrorLabel();
        BindClearError(urlBox, error);
        var content = DialogBody(Loc.T(titleKey), null,
            UiKit.Text(Loc.T("subs.name"), "fieldLabel"), nameBox,
            UiKit.Text(Loc.T("subs.url"), "fieldLabel"), urlBox, error,
            UiKit.Caption(Loc.T("subs.urlSecretHint")));
        var win = BuildWindow(Loc.T(titleKey), content, 520, 360);
        (string, string)? result = null;
        var row = ButtonRow(win, () =>
        {
            if (string.IsNullOrWhiteSpace(urlBox.Text))
            {
                ShowFieldError(urlBox, error, Loc.T("dialog.urlRequired"));
                return false;
            }
            return true;
        }, () =>
        {
            var n = (nameBox.Text ?? "").Trim();
            if (n.Length == 0)
                n = (urlBox.Text ?? "").Trim();
            result = (n, (urlBox.Text ?? "").Trim());
            win.Close(true);
        });
        content.Children.Add(row);
        FocusOnOpen(nameBox);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true ? result : null;
    }

    public static async Task<(string Name, string Format)?> RuleSetAsync(Window? owner, string kind, string titleKey)
    {
        if (owner is null)
            return null;
        var nameBox = new TextBox { Classes = { "field" }, PlaceholderText = kind == "domain" ? "my-domains" : "my-prefixes" };
        var error = ErrorLabel();
        BindClearError(nameBox, error);
        var formats = kind == "prefix"
            ? new[]
            {
                ("auto", "choice.ruleFormat.auto"),
                ("cidr", "choice.ruleFormat.cidr"),
                ("ssgo", "choice.ruleFormat.ssgo"),
            }
            : new[]
            {
                ("auto", "choice.ruleFormat.auto"),
                ("gob", "choice.ruleFormat.gob"),
                ("v2ray", "choice.ruleFormat.v2ray"),
                ("ssgo", "choice.ruleFormat.ssgo"),
            };
        var combo = new ComboBox { Classes = { "field" }, SelectedIndex = 0 };
        foreach (var (_, key) in formats)
            combo.Items.Add(Loc.T(key));

        var content = DialogBody(Loc.T(titleKey), null,
            UiKit.Text(Loc.T("dialog.namePrompt"), "fieldLabel"), nameBox, error,
            UiKit.Text(Loc.T("dialog.ruleFormat"), "fieldLabel"), combo,
            UiKit.Caption(Loc.T("rules.formatHint")));
        var win = BuildWindow(Loc.T(titleKey), content, 460, 320);
        (string, string)? result = null;
        var row = ButtonRow(win, () =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                ShowFieldError(nameBox, error, Loc.T("dialog.nameRequired"));
                return false;
            }
            return true;
        }, () =>
        {
            var idx = Math.Max(0, combo.SelectedIndex);
            result = ((nameBox.Text ?? "").Trim(), formats[idx].Item1);
            win.Close(true);
        }, "ui.create");
        content.Children.Add(row);
        FocusOnOpen(nameBox);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true ? result : null;
    }

    public static async Task<(string Url, string Format)?> RuleSetSourceAsync(
        Window? owner, string name, string url, string format, string kind = "domain")
    {
        if (owner is null)
            return null;
        var urlBox = new TextBox { Text = url, Classes = { "field" }, PlaceholderText = Loc.T("rules.sourcePlaceholder") };
        var formatItems = kind == "prefix"
            ? new[] { ("auto", "choice.ruleFormat.auto"), ("cidr", "choice.ruleFormat.cidr"), ("ssgo", "choice.ruleFormat.ssgo") }
            : new[] { ("auto", "choice.ruleFormat.auto"), ("gob", "choice.ruleFormat.gob"), ("v2ray", "choice.ruleFormat.v2ray"), ("ssgo", "choice.ruleFormat.ssgo") };
        var combo = new ComboBox { Classes = { "field" } };
        var selectedIndex = 0;
        for (var i = 0; i < formatItems.Length; i++)
        {
            combo.Items.Add(Loc.T(formatItems[i].Item2));
            if (string.Equals(formatItems[i].Item1, format, StringComparison.OrdinalIgnoreCase))
                selectedIndex = i;
        }
        combo.SelectedIndex = selectedIndex;

        var content = DialogBody(name, Loc.T("rules.pathReadonly"),
            UiKit.Text(Loc.T("ui.sourceUrl"), "fieldLabel"), urlBox,
            UiKit.Text(Loc.T("dialog.ruleFormat"), "fieldLabel"), combo,
            UiKit.Caption(Loc.T("rules.formatHint")));
        var win = BuildWindow(name, content, 520, 400);
        (string, string)? result = null;
        var row = ButtonRow(win, () => true, () =>
        {
            var idx = Math.Clamp(combo.SelectedIndex, 0, formatItems.Length - 1);
            result = ((urlBox.Text ?? "").Trim(), formatItems[idx].Item1);
            win.Close(true);
        }, "ui.save");
        content.Children.Add(row);
        FocusOnOpen(urlBox);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true ? result : null;
    }

    public static async Task<string?> JsonAsync(
        Window? owner, string title, string json, Func<string, string?>? validate = null)
    {
        if (owner is null)
            return null;
        var box = new TextBox
        {
            Text = json,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            FontSize = 12,
            TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Classes = { "field" },
        };
        var error = ErrorLabel();
        error.Margin = new Thickness(0, 8, 0, 0);
        BindClearError(box, error);
        var header = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 10),
            Children =
            {
                UiKit.Text(title, null, size: 18),
                UiKit.Text(Loc.T("profiles.rawJsonHint"), "caption", wrap: true),
            },
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        var win = BuildWindow(title, layout, 780, 700, canResize: true);
        win.MinWidth = 520;
        win.MinHeight = 420;
        string? result = null;
        var row = ButtonRow(win, () =>
        {
            if (validate is null)
                return true;
            var err = validate(box.Text ?? "");
            if (err is null)
                return true;
            ShowFieldError(box, error, err);
            return false;
        }, () =>
        {
            result = box.Text;
            win.Close(true);
        }, "profiles.applyRaw");
        Grid.SetRow(header, 0);
        Grid.SetRow(box, 1);
        Grid.SetRow(error, 2);
        Grid.SetRow(row, 3);
        layout.Children.Add(header);
        layout.Children.Add(box);
        layout.Children.Add(error);
        layout.Children.Add(row);
        var ok = await win.ShowDialog<bool?>(owner);
        return ok == true ? result : null;
    }

    public static async Task InfoAsync(Window? owner, string title, string text, string? subtitle = null)
    {
        if (owner is null)
            return;
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Classes = { "field" },
        };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(UiKit.Text(title, null, size: 18));
        if (!string.IsNullOrEmpty(subtitle))
            header.Children.Add(UiKit.Text(subtitle, "caption", wrap: true));

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var win = BuildWindow(title, layout, 620, 380, canResize: true);
        win.MinWidth = 420;
        win.MinHeight = 240;
        var close = new Button
        {
            Content = Loc.T("ui.close"),
            Classes = { "ghost" },
            IsDefault = true,
            IsCancel = true,
            MinWidth = 88,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        close.Click += (_, _) => win.Close(true);
        Grid.SetRow(header, 0);
        Grid.SetRow(box, 1);
        Grid.SetRow(close, 2);
        layout.Children.Add(header);
        layout.Children.Add(box);
        layout.Children.Add(close);
        await win.ShowDialog<bool?>(owner);
    }

    public static async Task<bool> ConfigDiffAsync(
        Window? owner,
        IReadOnlyList<ConfigDiffItem> diffs,
        bool offerRestart = true)
    {
        if (owner is null)
            return false;

        var monoFont = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
        var list = new StackPanel { Spacing = 8 };
        if (diffs.Count == 0)
        {
            list.Children.Add(UiKit.Text(Loc.T("ui.diffNone"), "caption", wrap: true));
        }
        else
        {
            foreach (var item in diffs)
            {
                var (tagKey, color) = item.Kind switch
                {
                    ConfigDiffKind.Added => ("ui.diffAdded", "#16A34A"),
                    ConfigDiffKind.Removed => ("ui.diffRemoved", "#DC2626"),
                    _ => ("ui.diffChanged", "#D97706"),
                };

                var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                headerRow.Children.Add(UiKit.Badge(Loc.T(tagKey), color));
                var pathText = new SelectableTextBlock
                {
                    Text = item.DisplayPath,
                    FontFamily = monoFont,
                    FontSize = 12.5,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                headerRow.Children.Add(pathText);

                var cardBody = new StackPanel { Spacing = 4 };
                cardBody.Children.Add(headerRow);

                if (item.Before is not null)
                {
                    cardBody.Children.Add(new SelectableTextBlock
                    {
                        Text = "- " + item.Before,
                        FontFamily = monoFont,
                        FontSize = 11.5,
                        Foreground = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#F87171" : "#B91C1C")),
                        TextWrapping = TextWrapping.Wrap,
                    });
                }
                if (item.After is not null)
                {
                    cardBody.Children.Add(new SelectableTextBlock
                    {
                        Text = "+ " + item.After,
                        FontFamily = monoFont,
                        FontSize = 11.5,
                        Foreground = new SolidColorBrush(Color.Parse(UiKit.IsDark ? "#4ADE80" : "#15803D")),
                        TextWrapping = TextWrapping.Wrap,
                    });
                }

                list.Children.Add(new Border
                {
                    Child = cardBody,
                    Padding = new Thickness(12, 8),
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#1F242D") : Color.Parse("#F8FAFC")),
                    BorderBrush = new SolidColorBrush(Color.Parse(color)),
                    BorderThickness = new Thickness(3, 1, 1, 1),
                });
            }
        }

        var scroll = new ScrollViewer
        {
            Content = list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 0),
        };

        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(UiKit.Text(Loc.T("ui.diffTitle"), null, size: 18));
        header.Children.Add(UiKit.Text(Loc.T("ui.diffSubtitle"), "caption", wrap: true));

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var win = BuildWindow(Loc.T("ui.diffTitle"), layout, 640, 440, canResize: true);
        win.MinWidth = 440;
        win.MinHeight = 280;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var close = new Button { Content = Loc.T("ui.close"), Classes = { "ghost" }, IsCancel = true, MinWidth = 88 };
        close.Click += (_, _) => win.Close(false);
        buttons.Children.Add(close);
        if (offerRestart && diffs.Count > 0)
        {
            var restart = new Button
            {
                Content = Loc.T("ui.restartCore"),
                Classes = { "primary" },
                IsDefault = true,
                MinWidth = 104,
            };
            restart.Click += (_, _) => win.Close(true);
            buttons.Children.Add(restart);
        }

        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(buttons, 2);
        layout.Children.Add(header);
        layout.Children.Add(scroll);
        layout.Children.Add(buttons);
        var result = await win.ShowDialog<bool?>(owner);
        return result == true;
    }
}

