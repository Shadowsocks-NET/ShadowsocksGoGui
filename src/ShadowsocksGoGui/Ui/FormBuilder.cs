using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>
/// Builds editors for shadowsocks-go configuration objects from <see cref="Schema"/>.
/// Everything is code-built so labels and help can be re-rendered instantly when the language changes.
/// </summary>
public sealed class FormBuilder
{
    private readonly bool _inlineHelp;

    /// <summary>
    /// Profile currently rendered by this builder. Editors can be opened for an inactive profile,
    /// so choice sources and defaults must come from this config instead of the active one.
    /// </summary>
    public ConfigFile? Context { get; set; }

    public FormBuilder(bool inlineHelp)
    {
        _inlineHelp = inlineHelp;
    }

    // -----------------------------------------------------------------------
    // Groups
    // -----------------------------------------------------------------------

    public Control BuildGroups(CfgObject model, TypeSpec spec, int depth = 0)
    {
        var host = new StackPanel { Spacing = 0 };
        var entries = new List<(GroupSpec Spec, Control Control)>();

        foreach (var group in spec.Groups)
        {
            var control = BuildGroup(model, group, spec.Key, depth);
            entries.Add((group, control));
            host.Children.Add(control);
        }

        void Sync()
        {
            foreach (var (gspec, control) in entries)
            {
                var visible = gspec.Visible?.Invoke(model) ?? true;
                control.IsVisible = visible;
            }
        }
        Sync();
        model.PropertyChanged += (_, _) => Sync();
        return host;
    }

    private Control BuildGroup(CfgObject model, GroupSpec group, string typeKey, int depth)
    {
        var body = BuildGroupBody(model, group, typeKey, depth);

        if (group.Advanced)
        {
            var header = new TextBlock
            {
                Text = group.TitleKey is null ? Loc.T("ui.advanced") : Loc.T(group.TitleKey),
                FontWeight = FontWeight.SemiBold,
                FontSize = 13.5,
            };
            var expander = new Expander
            {
                Header = header,
                Content = new Border { Padding = new Thickness(0, 8, 0, 0), Child = body },
                IsExpanded = false,
                Margin = new Thickness(0, 0, 0, 8),
            };
            return expander;
        }

        var panel = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 0, 8) };
        if (group.TitleKey is not null || group.DescKey is not null)
            panel.Children.Add(UiKit.SectionHeader(group.TitleKey, group.DescKey));
        panel.Children.Add(body);
        return panel;
    }

    private Control BuildGroupBody(CfgObject model, GroupSpec group, string typeKey, int depth)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto"),
        };
        var row = 0;
        var col = 0;
        void NextRow()
        {
            row++;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        foreach (var field in group.Fields)
        {
            var editor = BuildField(model, field, typeKey, depth);
            var full = IsFullWidth(field.Kind);
            if (full)
            {
                if (col != 0)
                {
                    NextRow();
                    col = 0;
                }
                Grid.SetRow(editor, row);
                Grid.SetColumn(editor, 0);
                Grid.SetColumnSpan(editor, 2);
                editor.Margin = new Thickness(0, 0, 0, 10);
                NextRow();
            }
            else
            {
                Grid.SetRow(editor, row);
                Grid.SetColumn(editor, col);
                editor.Margin = new Thickness(0, 0, col == 0 ? 12 : 0, 10);
                if (col == 0)
                {
                    col = 1;
                }
                else
                {
                    col = 0;
                    NextRow();
                }
            }
            grid.Children.Add(editor);
        }
        return grid;
    }

    private static bool IsFullWidth(FieldKind kind) => kind is
        FieldKind.Object or FieldKind.ObjectList or FieldKind.CustomDomainSets or FieldKind.CustomPrefixSets or
        FieldKind.CertPemList or FieldKind.MultilineText;

    private Control BuildField(CfgObject model, FieldSpec spec, string typeKey, int depth)
    {
        var property = model.GetType().GetProperty(spec.Prop,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
        if (property is null)
        {
            var missing = UiKit.Text($"Unknown property: {spec.Prop}", null, size: 12, wrap: true);
            missing.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
            return missing;
        }

        var label = Loc.Label(spec.Prop);
        var help = Loc.Help(typeKey, spec.Prop);
        var required = property.GetCustomAttribute<CfgRequiredAttribute>() is not null;
        var editor = BuildEditor(model, property, spec, typeKey, depth);
        return UiKit.FieldPanel(label, editor, help, required, _inlineHelp, IsFullWidth(spec.Kind));
    }

    private Control BuildEditor(CfgObject model, PropertyInfo property, FieldSpec spec, string typeKey, int depth)
    {
        var kind = spec.Kind;
        if (kind == FieldKind.Text)
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type == typeof(bool))
                kind = FieldKind.Bool;
            else if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
                     type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
                kind = FieldKind.Integer;
        }

        return kind switch
        {
            FieldKind.Text => BuildText(model, property, spec),
            FieldKind.MultilineText => BuildText(model, property, spec),
            FieldKind.Path => BuildPath(model, property, spec, folder: false),
            FieldKind.Folder => BuildPath(model, property, spec, folder: true),
            FieldKind.Integer => BuildInteger(model, property, spec),
            FieldKind.Bool => BuildBool(model, property),
            FieldKind.Choice => BuildChoice(model, property, spec),
            FieldKind.Duration => BuildDuration(model, property),
            FieldKind.Psk => BuildPsk(model, property),
            FieldKind.Base64 => BuildBase64(model, property, spec),
            FieldKind.Secret => BuildSecret(model, property),
            FieldKind.StringList or FieldKind.IntList or FieldKind.PrefixList or FieldKind.PortList or FieldKind.SecretList => BuildList(model, property, spec),
            FieldKind.Object => BuildNested(model, property, spec, depth),
            FieldKind.ObjectList => BuildObjectList(model, property, spec, depth),
            FieldKind.CertPemList => BuildObjectList(model, property, spec, depth),
            FieldKind.CustomDomainSets => BuildCustomSets(model, "domain"),
            FieldKind.CustomPrefixSets => BuildCustomSets(model, "prefix"),
            _ => BuildText(model, property, spec),
        };
    }

    // -----------------------------------------------------------------------
    // Scalar editors
    // -----------------------------------------------------------------------

    private Control BuildText(CfgObject model, PropertyInfo property, FieldSpec spec)
    {
        var multiline = spec.Kind == FieldKind.MultilineText;
        var box = new TextBox
        {
            Text = (string?)property.GetValue(model) ?? "",
            PlaceholderText = spec.Placeholder ?? "",
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            MinHeight = multiline ? 90 : 34,
            Classes = { "field" },
        };

        var updating = false;
        box.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            property.SetValue(model, box.Text ?? "");
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        };
        return box;
    }

    private Control BuildSecret(CfgObject model, PropertyInfo property)
    {
        var box = new TextBox
        {
            Text = (string?)property.GetValue(model) ?? "",
            Classes = { "field" },
            PlaceholderText = "••••••",
            PasswordChar = '●',
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
        };

        var reveal = new Button { Content = Loc.T("ui.show"), Classes = { "ghost" } };
        reveal.Click += (_, _) =>
        {
            var hidden = box.PasswordChar != '\0';
            box.PasswordChar = hidden ? '\0' : '●';
            reveal.Content = Loc.T(hidden ? "ui.hide" : "ui.show");
        };

        var updating = false;
        box.TextChanged += (_, _) =>
        {
            if (!updating)
                property.SetValue(model, box.Text ?? "");
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(box, 0);
        Grid.SetColumn(reveal, 1);
        reveal.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(box);
        row.Children.Add(reveal);
        return row;
    }

    private Control BuildInteger(CfgObject model, PropertyInfo property, FieldSpec spec)
    {
        var isUnsigned = property.PropertyType == typeof(ulong);
        var box = new TextBox
        {
            Text = FormatNumber(property.GetValue(model)),
            Classes = { "field" },
            PlaceholderText = "0",
        };
        var updating = false;

        void Commit()
        {
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0)
            {
                property.SetValue(model, isUnsigned ? (object)0UL : 0);
                ClearError(box);
                return;
            }

            if (isUnsigned)
            {
                if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
                {
                    MarkError(box);
                    return;
                }
                if ((spec.Min > 0 && v < (ulong)spec.Min) || (spec.Max > 0 && v > (ulong)spec.Max))
                {
                    MarkError(box);
                    return;
                }
                property.SetValue(model, v);
            }
            else
            {
                if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v))
                {
                    MarkError(box);
                    return;
                }
                if (v < spec.Min || v > spec.Max)
                {
                    MarkError(box);
                    return;
                }
                property.SetValue(model, (int)v);
            }
            ClearError(box);
        }

        box.TextChanged += (_, _) =>
        {
            if (!updating)
                Commit();
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = FormatNumber(property.GetValue(model));
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        };
        return box;
    }

    private static string FormatNumber(object? value) => value?.ToString() ?? "0";

    private Control BuildBool(CfgObject model, PropertyInfo property)
    {
        var check = new CheckBox
        {
            IsChecked = property.GetValue(model) is true,
            Classes = { "field" },
            Content = "",
        };
        var updating = false;
        check.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToggleButton.IsCheckedProperty || updating)
                return;
            property.SetValue(model, check.IsChecked == true);
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = property.GetValue(model) is true;
            if (check.IsChecked == value)
                return;
            updating = true;
            check.IsChecked = value;
            updating = false;
        };
        return check;
    }

    private Control BuildDuration(CfgObject model, PropertyInfo property)
    {
        var box = new TextBox
        {
            Text = (string?)property.GetValue(model) ?? "",
            PlaceholderText = "5m0s",
            Classes = { "field" },
        };
        var updating = false;
        box.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0 || IsGoDuration(text))
            {
                property.SetValue(model, text);
                ClearError(box);
            }
            else
            {
                MarkError(box);
            }
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        };
        return box;
    }

    private static readonly Regex GoDurationPattern = new(
        @"^(?:\d+(?:\.\d+)?(?:ns|us|µs|ms|s|m|h))+$|^0$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static bool IsGoDuration(string text) => GoDurationPattern.IsMatch(text);

    private Control BuildBase64(CfgObject model, PropertyInfo property, FieldSpec spec)
    {
        var box = new TextBox
        {
            Text = (string?)property.GetValue(model) ?? "",
            Classes = { "field" },
            AcceptsReturn = false,
            PlaceholderText = "base64…",
        };
        var updating = false;
        var status = UiKit.Text("", "caption");
        void UpdateStatus()
        {
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0)
            {
                status.Text = "";
                ClearError(box);
                return;
            }
            var len = PskUtil.DecodedLength(text);
            if (len < 0)
            {
                status.Text = Loc.T("ui.pskInvalid");
                MarkError(box);
            }
            else
            {
                status.Text = $"{len} {Loc.T("ui.bytesUnit")}";
                ClearError(box);
            }
        }
        box.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            property.SetValue(model, (box.Text ?? "").Trim());
            UpdateStatus();
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
            UpdateStatus();
        };
        UpdateStatus();
        return UiKit.Stack(4, box, status);
    }

    private Control BuildPsk(CfgObject model, PropertyInfo property)
    {
        var box = new TextBox
        {
            Text = (string?)property.GetValue(model) ?? "",
            Classes = { "field" },
            PlaceholderText = "base64…",
            PasswordChar = '●',
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
        };
        var gen = new Button { Content = Loc.T("ui.generate"), Classes = { "ghost" } };
        var reveal = new Button { Content = Loc.T("ui.show"), Classes = { "ghost" } };
        reveal.Click += (_, _) =>
        {
            var hidden = box.PasswordChar != '\0';
            box.PasswordChar = hidden ? '\0' : '●';
            reveal.Content = Loc.T(hidden ? "ui.hide" : "ui.show");
        };
        gen.Click += (_, _) =>
        {
            var protocol = GetProtocol(model);
            box.Text = PskUtil.Generate(protocol);
        };
        var status = UiKit.Text("", "caption");
        var updating = false;

        int Expected() => PskUtil.ExpectedKeyLength(GetProtocol(model));

        void UpdateStatus()
        {
            var text = (box.Text ?? "").Trim();
            var expected = Expected();
            if (text.Length == 0)
            {
                status.Text = "";
                ClearError(box);
                return;
            }
            var len = PskUtil.DecodedLength(text);
            if (len < 0)
            {
                status.Text = Loc.T("ui.pskInvalid");
                MarkError(box);
                return;
            }
            if (expected > 0 && len != expected)
            {
                status.Text = Loc.F("ui.pskDecoded", len, expected);
                MarkError(box);
            }
            else
            {
                status.Text = expected > 0 ? Loc.F("ui.pskDecoded", len, expected) : $"{len} {Loc.T("ui.bytesUnit")}";
                ClearError(box);
            }
        }

        box.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            property.SetValue(model, (box.Text ?? "").Trim());
            UpdateStatus();
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == property.Name)
            {
                var value = (string?)property.GetValue(model) ?? "";
                if (box.Text != value)
                {
                    updating = true;
                    box.Text = value;
                    updating = false;
                }
                UpdateStatus();
            }
            else if (e.PropertyName == "Protocol")
            {
                UpdateStatus();
            }
        };
        UpdateStatus();

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        Grid.SetColumn(box, 0);
        Grid.SetColumn(gen, 1);
        Grid.SetColumn(reveal, 2);
        gen.Margin = new Thickness(6, 0, 0, 0);
        reveal.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(box);
        row.Children.Add(gen);
        row.Children.Add(reveal);
        return UiKit.Stack(4, row, status);
    }

    private static string GetProtocol(CfgObject model)
    {
        if (model is ServerConfig s) return s.Protocol;
        if (model is ClientConfig c) return c.Protocol;
        var prop = model.GetType().GetProperty("Protocol");
        return prop?.GetValue(model) as string ?? PskUtil.Aes128;
    }

    private Control BuildChoice(CfgObject model, PropertyInfo property, FieldSpec spec)
    {
        var combo = new ComboBox
        {
            Classes = { "field" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "…",
        };
        var updating = false;
        EventHandler? hubHandler = null;

        void Reload()
        {
            var current = (string?)property.GetValue(model) ?? "";
            var values = new List<string>();
            if (spec.AllowEmpty)
                values.Add("");
            if (spec.Options.Length > 0)
            {
                foreach (var option in spec.Options)
                    if (option.Length > 0 && !values.Contains(option))
                        values.Add(option);
            }
            if (spec.OptionsSource.Length > 0)
            {
                foreach (var option in ChoiceHub.Get(spec.OptionsSource, Context))
                    if (option.Length > 0 && !values.Contains(option))
                        values.Add(option);
            }
            if (current.Length > 0 && !values.Contains(current))
                values.Add(current);

            var items = values.Select(v => new ComboBoxItem
            {
                Content = v.Length == 0 ? Loc.T("ui.defaultOption") : ChoiceHub.Display(v),
                Tag = v,
            }).ToList();

            updating = true;
            combo.ItemsSource = items;
            combo.SelectedItem = items.FirstOrDefault(i => (string)i.Tag! == current);
            updating = false;
        }

        Reload();
        combo.SelectionChanged += (_, _) =>
        {
            if (updating)
                return;
            var item = combo.SelectedItem as ComboBoxItem;
            if (item is null)
                return;
            var value = (string?)item.Tag ?? "";
            if (value == ((string?)property.GetValue(model) ?? ""))
                return;
            property.SetValue(model, value);
            ChoiceHub.Notify();
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == property.Name)
                Reload();
        };

        if (spec.OptionsSource.Length > 0)
        {
            hubHandler = (_, _) => Reload();
            combo.AttachedToVisualTree += (_, _) =>
            {
                if (hubHandler is not null)
                    ChoiceHub.Changed += hubHandler;
            };
            combo.DetachedFromVisualTree += (_, _) =>
            {
                if (hubHandler is not null)
                    ChoiceHub.Changed -= hubHandler;
            };
        }
        return combo;
    }

    private Control BuildNested(CfgObject model, PropertyInfo property, FieldSpec spec, int depth)
    {
        var value = property.GetValue(model) as CfgObject;
        if (value is null)
            return UiKit.Text("(null)", "caption");
        var itemSpec = Schema.ForKey(spec.ObjectType ?? value.GetType().Name);
        var inner = BuildGroups(value, itemSpec, depth + 1);
        var border = new Border
        {
            Child = inner,
            Padding = new Thickness(12, 10, 12, 2),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#20242C") : Color.Parse("#F7F8FA")),
            BorderBrush = new SolidColorBrush(UiKit.BorderColor),
            BorderThickness = new Thickness(1),
        };
        return border;
    }

    // -----------------------------------------------------------------------
    // Path pickers
    // -----------------------------------------------------------------------

    private Control BuildPath(CfgObject model, PropertyInfo property, FieldSpec spec, bool folder)
    {
        var box = new TextBox
        {
            Text = (string?)property.GetValue(model) ?? "",
            Classes = { "field" },
            PlaceholderText = folder ? "/path/to/folder" : "/path/to/file",
        };
        var browse = new Button { Content = Loc.T(folder ? "ui.browseFolder" : "ui.browseFile"), Classes = { "ghost" } };
        browse.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(box);
            if (top?.StorageProvider is null)
                return;
            try
            {
                if (folder)
                {
                    var result = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {
                        Title = Loc.T("ui.browseFolder"),
                        AllowMultiple = false,
                    });
                    if (result.Count > 0)
                        box.Text = result[0].TryGetLocalPath() ?? result[0].Path.ToString();
                }
                else
                {
                    var result = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = Loc.T("ui.browseFile"),
                        AllowMultiple = false,
                    });
                    if (result.Count > 0)
                        box.Text = result[0].TryGetLocalPath() ?? result[0].Path.ToString();
                }
            }
            catch
            {
            }
        };

        var updating = false;
        box.TextChanged += (_, _) =>
        {
            if (!updating)
                property.SetValue(model, box.Text ?? "");
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(box, 0);
        Grid.SetColumn(browse, 1);
        browse.Margin = new Thickness(6, 0, 0, 0);
        grid.Children.Add(box);
        grid.Children.Add(browse);
        return grid;
    }

    // -----------------------------------------------------------------------
    // List editors
    // -----------------------------------------------------------------------

    private Control BuildList(CfgObject model, PropertyInfo property, FieldSpec spec)
    {
        var list = property.GetValue(model) as IList;
        if (list is null)
            return UiKit.Text("(not a list)", "caption");

        var chips = new WrapPanel();
        var host = new StackPanel { Spacing = 6 };
        var inputRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var input = new TextBox
        {
            Classes = { "field" },
            PlaceholderText = ListPlaceholder(spec),
            MinWidth = 160,
            PasswordChar = spec.Kind == FieldKind.SecretList ? '●' : '\0',
        };
        var add = new Button { Content = Loc.T("ui.add"), Classes = { "ghost" } };
        ComboBox? picker = null;

        if (spec.OptionsSource.Length > 0 && spec.OptionsSource != "files")
        {
            picker = new ComboBox { Classes = { "field" }, MinWidth = 180 };
            input.IsVisible = false;
            inputRow.Children.Add(picker);
        }
        else
        {
            inputRow.Children.Add(input);
        }
        inputRow.Children.Add(add);

        void Rebuild()
        {
            chips.Children.Clear();
            if (list.Count == 0)
            {
                chips.Children.Add(UiKit.Empty("ui.emptyList"));
            }
            else
            {
                foreach (var item in list)
                {
                    var text = spec.Kind == FieldKind.SecretList
                        ? "••••••"
                        : item?.ToString() ?? "";
                    var chip = UiKit.Chip(text, () =>
                    {
                        list.Remove(item);
                        model.RaiseAnyChanged();
                        Rebuild();
                        ChoiceHub.Notify();
                    });
                    chips.Children.Add(chip);
                }
            }
            if (picker is not null)
            {
                var values = ChoiceHub.Get(spec.OptionsSource, Context)
                    .Where(v => !list.Cast<object?>().Any(x => x?.ToString() == v))
                    .ToList();
                picker.ItemsSource = values.Select(v => new ComboBoxItem { Content = ChoiceHub.Display(v), Tag = v }).ToList();
                picker.SelectedIndex = values.Count > 0 ? 0 : -1;
            }
        }

        async void AddValue()
        {
            string? value = null;
            if (picker is not null)
            {
                var item = picker.SelectedItem as ComboBoxItem;
                value = (string?)item?.Tag;
            }
            else
            {
                value = (input.Text ?? "").Trim();
            }
            if (string.IsNullOrWhiteSpace(value))
                return;

            var kind = spec.Kind;
            if (kind == FieldKind.IntList || kind == FieldKind.PortList)
            {
                if (!int.TryParse(value, out var number) || number < 0 || (kind == FieldKind.PortList && number > 65535))
                {
                    MarkError(input);
                    return;
                }
                ClearError(input);
                if (list.Cast<int>().Any(n => n == number))
                    return;
                list.Add(number);
            }
            else if (kind == FieldKind.PrefixList)
            {
                if (!IsPrefix(value))
                {
                    MarkError(input);
                    return;
                }
                ClearError(input);
                if (list.Cast<string>().Any(s => s == value))
                    return;
                list.Add(value);
            }
            else
            {
                if (list.Cast<string>().Any(s => s == value))
                    return;
                list.Add(value);
                if (spec.OptionsSource == "libraryDomainSets")
                    AutoDeclareDomainSet(value);
            }

            if (picker is null)
                input.Text = "";
            model.RaiseAnyChanged();
            Rebuild();
            ChoiceHub.Notify();
        }

        add.Click += (_, _) => AddValue();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                AddValue();
        };

        host.Children.Add(chips);
        host.Children.Add(inputRow);

        if (list is INotifyCollectionChanged incc)
            incc.CollectionChanged += (_, _) => Rebuild();
        Rebuild();
        return host;
    }

    private static string ListPlaceholder(FieldSpec spec) =>
        spec.Kind switch
        {
            FieldKind.IntList => "1, 2, 3",
            FieldKind.PrefixList => "1.1.1.1/32",
            FieldKind.PortList => "443",
            FieldKind.SecretList => "base64…",
            _ => "example.com",
        };

    private static bool IsPrefix(string value)
    {
        var slash = value.IndexOf('/');
        var addrText = slash >= 0 ? value[..slash] : value;
        if (!IPAddress.TryParse(addrText, out var addr))
            return false;
        if (slash < 0)
            return true;
        if (!int.TryParse(value[(slash + 1)..], out var bits))
            return false;
        var max = addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        return bits >= 0 && bits <= max;
    }

    private void AutoDeclareDomainSet(string name)
    {
        var cfg = Context;
        if (cfg is null || name.Length == 0)
            return;
        if (cfg.Router.DomainSets.Any(s => s.Name == name))
            return;
        var info = RuleSetService.Find("domain", name);
        if (info is null)
            return;
        cfg.Router.DomainSets.Add(new DomainSetConfig { Name = name, Path = info.Path });
        cfg.RaiseAnyChanged();
        ChoiceHub.Notify();
    }

    // -----------------------------------------------------------------------
    // Object lists
    // -----------------------------------------------------------------------

    public Control BuildObjectCollection(CfgObject owner, IList list, string itemType, Func<CfgObject> factory, int depth = 0)
    {
        var spec = new FieldSpec { ObjectType = itemType, Factory = factory };
        return BuildObjectListCore(owner, list, spec, depth);
    }

    private Control BuildObjectList(CfgObject model, PropertyInfo property, FieldSpec spec, int depth)
    {
        return BuildObjectListCore(model, property.GetValue(model) as IList, spec, depth);
    }

    private Control BuildObjectListCore(CfgObject model, IList? list, FieldSpec spec, int depth)
    {
        if (list is null)
            return UiKit.Text("(not a list)", "caption");

        var itemsHost = new StackPanel { Spacing = 0 };
        var add = new Button { Content = Loc.T("ui.add"), Classes = { "ghost" } };
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Spacing = 8,
        };
        header.Children.Add(add);

        void Rebuild()
        {
            itemsHost.Children.Clear();
            if (list.Count == 0)
            {
                itemsHost.Children.Add(UiKit.Empty("ui.emptyList"));
                return;
            }
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i] as CfgObject;
                if (item is null)
                    continue;
                var itemSpecKey = spec.ObjectType ?? item.GetType().Name;
                var itemSpec = Schema.ForKey(itemSpecKey);
                var card = BuildItemCard(model, list, item, itemSpec, i, depth, Rebuild);
                itemsHost.Children.Add(card);
            }
        }

        void AddItem()
        {
            if (spec.Factory is null)
                return;
            var item = spec.Factory();
            ApplyDefaults(item, list);
            list.Add(item);
            model.RaiseAnyChanged();
            Rebuild();
            ChoiceHub.Notify();
        }

        add.Click += (_, _) => AddItem();
        Rebuild();

        if (list is INotifyCollectionChanged incc)
            incc.CollectionChanged += (_, _) => Rebuild();

        return UiKit.Stack(8, header, itemsHost);
    }

    private Control BuildItemCard(CfgObject owner, IList list, CfgObject item, TypeSpec spec, int index, int depth, Action rebuild)
    {
        var title = UiKit.Text(ItemTitle(item, index), null, size: 13);
        title.FontWeight = FontWeight.SemiBold;
        var subtitle = UiKit.Text(ItemSubtitle(item), "caption");
        subtitle.IsVisible = ItemSubtitle(item).Length > 0;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (spec.Key == "route")
        {
            var up = new Button { Content = "↑", Classes = { "link" } };
            up.IsEnabled = index > 0;
            up.Click += (_, _) => Move(list, index, index - 1, owner, rebuild);
            var down = new Button { Content = "↓", Classes = { "link" } };
            down.IsEnabled = index < list.Count - 1;
            down.Click += (_, _) => Move(list, index, index + 1, owner, rebuild);
            actions.Children.Add(up);
            actions.Children.Add(down);
        }
        var remove = new Button { Content = Loc.T("ui.remove"), Classes = { "dangerLink" } };
        remove.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(remove);
            if (AppHost.Settings.ConfirmDestructiveActions && top is Window win)
            {
                if (!await Dialogs.ConfirmAsync(win, Loc.T("ui.confirmDeleteTitle"), Loc.T("ui.removeItem")))
                    return;
            }
            list.Remove(item);
            owner.RaiseAnyChanged();
            rebuild();
            ChoiceHub.Notify();
        };
        actions.Children.Add(remove);

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(title);
        if (subtitle.IsVisible)
            titles.Children.Add(subtitle);
        Grid.SetColumn(titles, 0);
        Grid.SetColumn(actions, 1);
        head.Children.Add(titles);
        head.Children.Add(actions);

        var detailsHost = new StackPanel { IsVisible = false };
        var toggle = new Button
        {
            Content = Loc.T("ui.editItem"),
            Classes = { "link" },
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var built = false;
        toggle.Click += (_, _) =>
        {
            if (!built)
            {
                try
                {
                    detailsHost.Children.Add(new Border
                    {
                        Padding = new Thickness(0, 6, 0, 0),
                        Child = BuildGroups(item, spec, depth + 1),
                    });
                }
                catch (Exception ex)
                {
                    Diag.Exception("Expand item", ex);
                    detailsHost.Children.Add(UiKit.Text(ex.Message, "caption", wrap: true));
                }
                built = true;
            }
            detailsHost.IsVisible = !detailsHost.IsVisible;
            toggle.Content = Loc.T(detailsHost.IsVisible ? "ui.collapseItem" : "ui.editItem");
        };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(head);
        content.Children.Add(UiKit.Separator());
        content.Children.Add(toggle);
        content.Children.Add(detailsHost);

        item.PropertyChanged += (_, _) =>
        {
            title.Text = ItemTitle(item, index);
            var sub = ItemSubtitle(item);
            subtitle.Text = sub;
            subtitle.IsVisible = sub.Length > 0;
        };

        var border = new Border
        {
            Child = content,
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#1E222A") : Color.Parse("#FBFCFD")),
            BorderBrush = new SolidColorBrush(UiKit.BorderColor),
            BorderThickness = new Thickness(1),
        };
        return border;
    }

    private static void Move(IList list, int from, int to, CfgObject owner, Action rebuild)
    {
        if (to < 0 || to >= list.Count)
            return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        owner.RaiseAnyChanged();
        rebuild();
    }

    internal static string ItemTitle(CfgObject item, int index)
    {
        string? value = null;
        foreach (var name in new[] { "Name", "Username", "Address", "CertPath" })
        {
            var prop = item.GetType().GetProperty(name);
            var v = prop?.GetValue(item) as string;
            if (!string.IsNullOrWhiteSpace(v))
            {
                value = v;
                break;
            }
        }
        if (value is null)
            value = item switch
            {
                UserInfo => $"user {index + 1}",
                CertConfig => $"cert {index + 1}",
                EncryptedClientHelloKey => $"ECH {index + 1}",
                TcpListenerConfig => $"tcp {index + 1}",
                UdpListenerConfig => $"udp {index + 1}",
                UnixListenerConfig => $"unix {index + 1}",
                ApiListenerConfig => $"api {index + 1}",
                _ => $"{item.GetType().Name} {index + 1}",
            };
        return value;
    }

    private static string ItemSubtitle(CfgObject item) => item switch
    {
        ServerConfig s => s.Protocol + (s.TcpListeners.Count > 0 ? " · " + s.TcpListeners[0].Address : ""),
        ClientConfig c => c.Protocol + (c.Endpoint.Length > 0 ? " · " + c.Endpoint : ""),
        TcpListenerConfig l => l.Network + " " + l.Address,
        UdpListenerConfig l => l.Network + " " + l.Address,
        UnixListenerConfig l => l.Network + " " + l.Address,
        ApiListenerConfig l => l.Network + " " + l.Address,
        ResolverConfig d => (d.Type.Length == 0 ? "plain" : d.Type) + (d.AddrPort.Length > 0 ? " · " + d.AddrPort : ""),
        RouteConfig r => (r.Client.Length > 0 ? r.Client : "?") + (r.Network.Length > 0 ? " · " + r.Network : ""),
        ClientGroupConfig g => $"TCP {g.Tcp.Clients.Count} · UDP {g.Udp.Clients.Count}",
        _ => "",
    };

    private void ApplyDefaults(CfgObject item, IList siblings)
    {
        switch (item)
        {
            case ServerConfig s:
                s.Name = UniqueName(siblings, s.Name.Length > 0 ? s.Name : "server");
                if (s.TcpListeners.Count == 0)
                {
                    var tcp = new TcpListenerConfig { Network = "tcp", Address = "127.0.0.1:1080" };
                    var port = 1080;
                    while (siblings.Cast<CfgObject>().OfType<ServerConfig>().Any(o =>
                               o.TcpListeners.Any(t => t.Address == tcp.Address)))
                    {
                        port++;
                        tcp.Address = "127.0.0.1:" + port;
                    }
                    s.TcpListeners.Add(tcp);
                }
                if (Protocols.IsSs2022(s.Protocol) && s.Psk.Length == 0)
                    s.Psk = PskUtil.Generate(s.Protocol);
                break;

            case ClientConfig c:
                c.Name = UniqueName(siblings, c.Name.Length > 0 ? c.Name : "client");
                if (c.Protocol.Length == 0)
                    c.Protocol = PskUtil.Aes128;
                if (c.Endpoint.Length == 0 && c.TcpAddress.Length == 0)
                    c.Endpoint = "127.0.0.1:8388";
                c.EnableTcp = true;
                c.EnableUdp = true;
                c.Mtu = 1500;
                if (Protocols.IsSs2022(c.Protocol) && c.Psk.Length == 0)
                    c.Psk = PskUtil.Generate(c.Protocol);
                break;

            case ClientGroupConfig g:
                g.Name = UniqueName(siblings, g.Name.Length > 0 ? g.Name : "group");
                break;

            case ResolverConfig d:
                d.Name = UniqueName(siblings, d.Name.Length > 0 ? d.Name : "dns");
                break;

            case RouteConfig r:
                r.Name = UniqueName(siblings, r.Name.Length > 0 ? r.Name : "route");
                if (r.Client.Length == 0)
                {
                    var cfg = Context;
                    r.Client = cfg?.Router.DefaultTcpClientName is { Length: > 0 } def
                        ? def
                        : cfg?.Clients.FirstOrDefault()?.Name ?? "reject";
                }
                break;

            case CertListConfig cl:
                cl.Name = UniqueName(siblings, cl.Name.Length > 0 ? cl.Name : "cert");
                break;

            case X509PoolConfig pool:
                pool.Name = UniqueName(siblings, pool.Name.Length > 0 ? pool.Name : "ca");
                break;
        }
    }

    internal static string UniqueName(IList siblings, string baseName)
    {
        var existing = siblings.Cast<CfgObject>()
            .Select(o => o.GetType().GetProperty("Name")?.GetValue(o) as string)
            .Where(n => !string.IsNullOrEmpty(n))
            .ToHashSet();
        var name = baseName;
        if (!existing.Contains(name))
            return name;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName}-{i}";
            if (!existing.Contains(candidate))
                return candidate;
        }
        return baseName + "-" + Guid.NewGuid().ToString("N")[..4];
    }

    // -----------------------------------------------------------------------
    // Rule set declarations (router.domainSets / prefixSets)
    // -----------------------------------------------------------------------

    private Control BuildCustomSets(CfgObject model, string kind)
    {
        var router = model as RouterConfig;
        if (router is null)
            return UiKit.Text("(router only)", "caption");

        var list = kind == "domain" ? (IList)router.DomainSets : router.PrefixSets;
        var items = new StackPanel { Spacing = 0 };

        void Rebuild()
        {
            items.Children.Clear();
            if (list.Count == 0)
                items.Children.Add(UiKit.Empty("ui.emptyList"));
            for (var i = 0; i < list.Count; i++)
            {
                var set = list[i] as CfgObject;
                if (set is null)
                    continue;
                items.Children.Add(BuildSetRow(router, list, set, kind, Rebuild));
            }
        }

        var add = new Button { Content = Loc.T("ui.add"), Classes = { "ghost" } };
        add.Click += (_, _) =>
        {
            if (kind == "domain")
            {
                var used = list.Cast<DomainSetConfig>().Select(s => s.Name).ToHashSet();
                var available = RuleSetService.ForKind("domain").FirstOrDefault(s => !used.Contains(s.Name));
                var name = available?.Name ?? FormBuilder.UniqueName(list, "domains");
                list.Add(new DomainSetConfig { Name = name, Path = available?.Path ?? "" });
            }
            else
            {
                var usedNames = list.Cast<PrefixSetConfig>().Select(s => s.Name).ToHashSet();
                var available = RuleSetService.ForKind("prefix").FirstOrDefault(s => !usedNames.Contains(s.Name));
                var name = available?.Name ?? FormBuilder.UniqueName(list, "prefixes");
                list.Add(new PrefixSetConfig { Name = name, Path = available?.Path ?? "" });
            }
            router.RaiseAnyChanged();
            Rebuild();
            ChoiceHub.Notify();
        };

        Rebuild();
        if (list is INotifyCollectionChanged incc)
            incc.CollectionChanged += (_, _) => Rebuild();

        return UiKit.Stack(8, items, UiKit.Row(8, add));
    }

    private Control BuildSetRow(RouterConfig router, IList list, CfgObject set, string kind, Action rebuild)
    {
        var nameBox = new TextBox { Text = GetName(set), Classes = { "field" } };
        var pathBox = new TextBox { Text = GetPath(set), Classes = { "field" } };
        var nameProp = set.GetType().GetProperty("Name")!;
        var pathProp = set.GetType().GetProperty("Path")!;

        nameBox.TextChanged += (_, _) =>
        {
            nameProp.SetValue(set, nameBox.Text ?? "");
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };
        pathBox.TextChanged += (_, _) =>
        {
            pathProp.SetValue(set, pathBox.Text ?? "");
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };

        var library = new ComboBox { Classes = { "field" }, MinWidth = 160 };
        var libs = RuleSetService.ForKind(kind).Select(s => new ComboBoxItem { Content = s.Name, Tag = s.Path }).ToList();
        library.ItemsSource = libs;
        var currentPath = pathBox.Text ?? "";
        var matched = libs.FirstOrDefault(i => string.Equals((string?)i.Tag, currentPath, StringComparison.OrdinalIgnoreCase));
        if (matched is not null)
            library.SelectedItem = matched;
        library.PlaceholderText = Loc.T("rules.catalog");
        library.SelectionChanged += (_, _) =>
        {
            var item = library.SelectedItem as ComboBoxItem;
            if (item is null)
                return;
            var name = item.Content?.ToString() ?? "";
            var path = (string?)item.Tag ?? "";
            nameBox.Text = name;
            pathBox.Text = path;
            nameProp.SetValue(set, name);
            pathProp.SetValue(set, path);
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };

        var browse = new Button { Content = "…", Classes = { "ghost" } };
        browse.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(browse);
            if (top?.StorageProvider is null)
                return;
            var result = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("ui.browseFile"),
                AllowMultiple = false,
            });
            if (result.Count > 0)
                pathBox.Text = result[0].TryGetLocalPath() ?? result[0].Path.ToString();
        };

        var del = new Button { Content = Loc.T("ui.remove"), Classes = { "dangerLink" } };
        del.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(del);
            if (AppHost.Settings.ConfirmDestructiveActions && top is Window win)
            {
                if (!await Dialogs.ConfirmAsync(win, Loc.T("ui.confirmDeleteTitle"), Loc.T("ui.removeItem")))
                    return;
            }
            list.Remove(set);
            router.RaiseAnyChanged();
            rebuild();
            ChoiceHub.Notify();
        };

        var first = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto") };
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(library, 1);
        Grid.SetColumn(del, 2);
        library.Margin = new Thickness(6, 0, 0, 0);
        del.Margin = new Thickness(6, 0, 0, 0);
        first.Children.Add(nameBox);
        first.Children.Add(library);
        first.Children.Add(del);

        var second = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(pathBox, 0);
        Grid.SetColumn(browse, 1);
        browse.Margin = new Thickness(6, 0, 0, 0);
        second.Children.Add(pathBox);
        second.Children.Add(browse);

        return UiKit.Stack(5, first, second, UiKit.Separator());
    }

    private static string GetName(CfgObject set) => set.GetType().GetProperty("Name")?.GetValue(set) as string ?? "";
    private static string GetPath(CfgObject set) => set.GetType().GetProperty("Path")?.GetValue(set) as string ?? "";

    // -----------------------------------------------------------------------
    // Styling helpers
    // -----------------------------------------------------------------------

    internal static void MarkError(TextBox box)
    {
        box.BorderBrush = new SolidColorBrush(Color.Parse("#DC2626"));
    }

    internal static void ClearError(TextBox box)
    {
        box.ClearValue(TextBox.BorderBrushProperty);
    }
}
