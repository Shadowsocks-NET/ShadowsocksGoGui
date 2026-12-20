using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json.Serialization;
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
    private readonly List<Action> _unsubscribers = new();

    /// <summary>
    /// Profile currently rendered by this builder. Editors can be opened for an inactive profile,
    /// so choice sources and defaults must come from this config instead of the active one.
    /// </summary>
    public ConfigFile? Context { get; set; }

    /// <summary>Name of the profile currently rendered by this builder (used to highlight running-core diffs).</summary>
    public string? ProfileName { get; set; }

    public FormBuilder(bool inlineHelp)
    {
        _inlineHelp = inlineHelp;
    }

    /// <summary>Detaches every model, collection and ChoiceHub listener created by this builder.</summary>
    public void ClearSubscriptions()
    {
        for (var i = _unsubscribers.Count - 1; i >= 0; i--)
        {
            try { _unsubscribers[i](); }
            catch { }
        }
        _unsubscribers.Clear();
    }

    private void SubscribePropertyChanged(Control owner, INotifyPropertyChanged model, PropertyChangedEventHandler handler)
    {
        var subscribed = true;
        model.PropertyChanged += handler;
        void Detach()
        {
            if (!subscribed)
                return;
            subscribed = false;
            model.PropertyChanged -= handler;
        }
        owner.AttachedToVisualTree += (_, _) =>
        {
            if (subscribed)
                return;
            subscribed = true;
            model.PropertyChanged += handler;
        };
        owner.DetachedFromVisualTree += (_, _) => Detach();
        _unsubscribers.Add(Detach);
    }

    private void SubscribeCollectionChanged(Control owner, INotifyCollectionChanged collection, NotifyCollectionChangedEventHandler handler)
    {
        var subscribed = true;
        collection.CollectionChanged += handler;
        void Detach()
        {
            if (!subscribed)
                return;
            subscribed = false;
            collection.CollectionChanged -= handler;
        }
        owner.AttachedToVisualTree += (_, _) =>
        {
            if (subscribed)
                return;
            subscribed = true;
            collection.CollectionChanged += handler;
        };
        owner.DetachedFromVisualTree += (_, _) => Detach();
        _unsubscribers.Add(Detach);
    }

    private void SubscribeChoiceHub(Control owner, EventHandler handler)
    {
        var subscribed = false;
        void Detach()
        {
            if (!subscribed)
                return;
            subscribed = false;
            ChoiceHub.Changed -= handler;
        }
        owner.AttachedToVisualTree += (_, _) =>
        {
            if (subscribed)
                return;
            subscribed = true;
            ChoiceHub.Changed += handler;
        };
        owner.DetachedFromVisualTree += (_, _) => Detach();
        _unsubscribers.Add(Detach);
    }

    private void SubscribeRestartDiff(Control owner, Action sync)
    {
        var subscribed = false;
        void OnChanged(object? _, EventArgs __) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (subscribed)
                    sync();
            });
        void Detach()
        {
            if (!subscribed)
                return;
            subscribed = false;
            AppHost.RestartNeededChanged -= OnChanged;
            AppHost.Core.StateChanged -= OnChanged;
        }
        owner.AttachedToVisualTree += (_, _) =>
        {
            if (!subscribed)
            {
                subscribed = true;
                AppHost.RestartNeededChanged += OnChanged;
                AppHost.Core.StateChanged += OnChanged;
            }
            sync();
        };
        owner.DetachedFromVisualTree += (_, _) => Detach();
        _unsubscribers.Add(Detach);
        sync();
    }

    private bool IsPathModified(string path) =>
        !string.IsNullOrEmpty(path) &&
        AppHost.Core.IsRunning &&
        AppHost.ActiveProfileModifiedWhileRunning &&
        ProfileName is not null &&
        string.Equals(ProfileName, AppHost.CurrentProfileName, StringComparison.Ordinal) &&
        ConfigDiff.MatchesPathOrDescendant(AppHost.RunningConfigChangedPaths, path);

    private static string GetJsonName(PropertyInfo property)
    {
        var attr = property.GetCustomAttribute<JsonPropertyNameAttribute>();
        if (attr is not null && !string.IsNullOrEmpty(attr.Name))
            return attr.Name;
        var name = property.Name;
        return name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static string CombinePath(string basePath, string segment) =>
        string.IsNullOrEmpty(basePath) ? segment : basePath + "." + segment;

    // -----------------------------------------------------------------------
    // Groups
    // -----------------------------------------------------------------------

    public Control BuildGroups(CfgObject model, TypeSpec spec, int depth = 0, string basePath = "")
    {
        var host = new StackPanel { Spacing = 0 };
        var entries = new List<(GroupSpec Spec, Control Control)>();

        foreach (var group in spec.Groups)
        {
            var control = BuildGroup(model, group, spec.Key, depth, basePath);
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
        SubscribePropertyChanged(host, model, (_, _) => Sync());
        return host;
    }

    private Control BuildGroup(CfgObject model, GroupSpec group, string typeKey, int depth, string basePath)
    {
        var body = BuildGroupBody(model, group, typeKey, depth, basePath);

        if (group.Advanced)
        {
            var headerText = new TextBlock
            {
                Text = group.TitleKey is null ? Loc.T("ui.advanced") : Loc.T(group.TitleKey),
                FontWeight = FontWeight.SemiBold,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var modBadge = UiKit.Badge(Loc.T("ui.modifiedBadge"), "#D97706");
            modBadge.IsVisible = false;
            var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            headerRow.Children.Add(headerText);
            headerRow.Children.Add(modBadge);

            var groupPaths = new List<string>(group.Fields.Length);
            foreach (var f in group.Fields)
            {
                var prop = model.GetType().GetProperty(f.Prop,
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (prop is not null)
                    groupPaths.Add(CombinePath(basePath, GetJsonName(prop)));
            }

            var expander = new Expander
            {
                Header = headerRow,
                Content = new Border { Padding = new Thickness(0, 8, 0, 0), Child = body },
                IsExpanded = false,
                Margin = new Thickness(0, 0, 0, 8),
            };
            SubscribeRestartDiff(expander, () =>
            {
                var any = false;
                foreach (var p in groupPaths)
                {
                    if (IsPathModified(p))
                    {
                        any = true;
                        break;
                    }
                }
                modBadge.IsVisible = any;
            });
            return expander;
        }

        var panel = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 0, 8) };
        if (group.TitleKey is not null || group.DescKey is not null)
            panel.Children.Add(UiKit.SectionHeader(group.TitleKey, group.DescKey));
        panel.Children.Add(body);
        return panel;
    }

    private Control BuildGroupBody(CfgObject model, GroupSpec group, string typeKey, int depth, string basePath)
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
            var editor = BuildField(model, field, typeKey, depth, basePath);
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

    private Control BuildField(CfgObject model, FieldSpec spec, string typeKey, int depth, string basePath)
    {
        var property = model.GetType().GetProperty(spec.Prop,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
        if (property is null)
        {
            var missing = UiKit.Text($"Unknown property: {spec.Prop}", null, size: 12, wrap: true);
            missing.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
            return missing;
        }

        var fieldPath = CombinePath(basePath, GetJsonName(property));
        var label = Loc.Label(spec.Prop);
        var help = Loc.Help(typeKey, spec.Prop);
        var required = property.GetCustomAttribute<CfgRequiredAttribute>() is not null;
        var editor = BuildEditor(model, property, spec, typeKey, depth, fieldPath);
        var modBadge = UiKit.Badge(Loc.T("ui.modifiedBadge"), "#D97706");
        modBadge.IsVisible = false;
        var panel = UiKit.FieldPanel(label, editor, help, required, _inlineHelp, IsFullWidth(spec.Kind), modBadge);

        var isContainer = spec.Kind is FieldKind.Object or FieldKind.ObjectList or FieldKind.CertPemList or FieldKind.CustomDomainSets or FieldKind.CustomPrefixSets;
        var wrap = new Border { Child = panel };
        SubscribeRestartDiff(wrap, () =>
        {
            var modified = IsPathModified(fieldPath);
            modBadge.IsVisible = modified;
            if (!isContainer)
            {
                if (modified)
                {
                    wrap.BorderBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
                    wrap.BorderThickness = new Thickness(3, 0, 0, 0);
                    wrap.Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#2B2312") : Color.Parse("#FFFBEB"));
                    wrap.CornerRadius = new CornerRadius(6);
                    wrap.Padding = new Thickness(8, 5, 6, 5);
                }
                else
                {
                    wrap.BorderBrush = null;
                    wrap.BorderThickness = new Thickness(0);
                    wrap.Background = null;
                    wrap.CornerRadius = new CornerRadius(0);
                    wrap.Padding = new Thickness(0);
                }
            }
        });
        return wrap;
    }

    private Control BuildEditor(CfgObject model, PropertyInfo property, FieldSpec spec, string typeKey, int depth, string fieldPath)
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
            FieldKind.Mtu => BuildMtu(model, property, spec),
            FieldKind.Bool => BuildBool(model, property),
            FieldKind.Choice => BuildChoice(model, property, spec),
            FieldKind.Duration => BuildDuration(model, property),
            FieldKind.Psk => BuildPsk(model, property),
            FieldKind.Base64 => BuildBase64(model, property, spec),
            FieldKind.Secret => BuildSecret(model, property),
            FieldKind.StringList or FieldKind.IntList or FieldKind.PrefixList or FieldKind.PortList or FieldKind.SecretList => BuildList(model, property, spec),
            FieldKind.Object => BuildNested(model, property, spec, depth, fieldPath),
            FieldKind.ObjectList => BuildObjectList(model, property, spec, depth, fieldPath),
            FieldKind.CertPemList => BuildObjectList(model, property, spec, depth, fieldPath),
            FieldKind.CustomDomainSets => BuildCustomSets(model, "domain", fieldPath),
            FieldKind.CustomPrefixSets => BuildCustomSets(model, "prefix", fieldPath),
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
            var next = box.Text ?? "";
            if (next == ((string?)property.GetValue(model) ?? ""))
                return;
            property.SetValue(model, next);
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });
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
            if (updating)
                return;
            var next = box.Text ?? "";
            if (next == ((string?)property.GetValue(model) ?? ""))
                return;
            property.SetValue(model, next);
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });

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
        var targetType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var isUnsigned = targetType == typeof(ulong);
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
                property.SetValue(model, Convert.ChangeType(0, targetType, CultureInfo.InvariantCulture));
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
                if ((spec.Min > 0 && v < (ulong)spec.Min) || (spec.Max < long.MaxValue && spec.Max > 0 && v > (ulong)spec.Max))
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
                try
                {
                    property.SetValue(model, Convert.ChangeType(v, targetType, CultureInfo.InvariantCulture));
                }
                catch (OverflowException)
                {
                    MarkError(box);
                    return;
                }
            }
            ClearError(box);
        }

        box.TextChanged += (_, _) =>
        {
            if (!updating)
                Commit();
        };
        box.LostFocus += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(box.Text))
            {
                updating = true;
                box.Text = FormatNumber(property.GetValue(model));
                updating = false;
            }
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = FormatNumber(property.GetValue(model));
            // Allow clearing the box while focused without immediately forcing "0" back in.
            if (box.IsFocused && string.IsNullOrWhiteSpace(box.Text) && value == "0")
                return;
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });
        return box;
    }

    private static string FormatNumber(object? value) => value?.ToString() ?? "0";

    internal static readonly int[] MtuPresets = [0, 1500, 1492, 1480, 1452, 1440, 1420, 1400, 1280];

    private Control BuildMtu(CfgObject model, PropertyInfo property, FieldSpec spec)
    {
        var combo = new ComboBox
        {
            Classes = { "field" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var items = new List<ComboBoxItem>(MtuPresets.Length + 1);
        foreach (var preset in MtuPresets)
        {
            items.Add(new ComboBoxItem
            {
                Content = Loc.T($"choice.mtu.{preset}"),
                Tag = preset,
            });
        }
        var customItem = new ComboBoxItem
        {
            Content = Loc.T("choice.mtu.custom"),
            Tag = null,
        };
        items.Add(customItem);
        combo.ItemsSource = items;

        var customBox = new TextBox
        {
            Classes = { "field" },
            PlaceholderText = "1492",
            IsVisible = false,
        };

        var updating = false;
        int CurrentValue() => property.GetValue(model) is int v ? v : 0;

        void SyncFromModel(bool keepCustomOpen = false)
        {
            var current = CurrentValue();
            var matched = items.FirstOrDefault(i => i.Tag is int p && p == current);
            updating = true;
            if (keepCustomOpen)
            {
                combo.SelectedItem = customItem;
                customBox.IsVisible = true;
            }
            else if (matched is not null)
            {
                combo.SelectedItem = matched;
                customBox.IsVisible = false;
                ClearError(customBox);
            }
            else
            {
                combo.SelectedItem = customItem;
                customBox.IsVisible = true;
            }
            if (!customBox.IsFocused)
                customBox.Text = current.ToString(CultureInfo.InvariantCulture);
            updating = false;
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (updating)
                return;
            if (combo.SelectedItem is not ComboBoxItem item)
                return;
            if (item.Tag is int preset)
            {
                customBox.IsVisible = false;
                ClearError(customBox);
                if (CurrentValue() != preset)
                    property.SetValue(model, preset);
            }
            else
            {
                updating = true;
                customBox.Text = CurrentValue().ToString(CultureInfo.InvariantCulture);
                customBox.IsVisible = true;
                updating = false;
                customBox.Focus();
                customBox.SelectAll();
            }
        };

        customBox.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var text = (customBox.Text ?? "").Trim();
            if (text.Length == 0)
            {
                ClearError(customBox);
                if (CurrentValue() != 0)
                    property.SetValue(model, 0);
                return;
            }
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ||
                v < spec.Min || v > spec.Max)
            {
                MarkError(customBox);
                return;
            }
            ClearError(customBox);
            if (CurrentValue() != v)
                property.SetValue(model, v);
        };

        customBox.LostFocus += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(customBox.Text))
            {
                updating = true;
                customBox.Text = CurrentValue().ToString(CultureInfo.InvariantCulture);
                updating = false;
            }
            SyncFromModel();
        };

        SubscribePropertyChanged(combo, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            SyncFromModel(keepCustomOpen: customBox.IsFocused);
        });

        SyncFromModel();
        return UiKit.Stack(6, combo, customBox);
    }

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
        SubscribePropertyChanged(check, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = property.GetValue(model) is true;
            if (check.IsChecked == value)
                return;
            updating = true;
            check.IsChecked = value;
            updating = false;
        });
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
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });
        return box;
    }

    private static readonly Regex GoDurationPattern = new(
        @"^(?:\d+(?:\.\d+)?(?:ns|us|µs|μs|ms|s|m|h))+$|^0$",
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
        SubscribePropertyChanged(box, model, (_, e) =>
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
        });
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
        SubscribePropertyChanged(box, model, (_, e) =>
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
        });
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
        List<string>? lastValues = null;
        string? lastCurrent = null;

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

            if (lastValues is not null &&
                string.Equals(lastCurrent, current, StringComparison.Ordinal) &&
                lastValues.SequenceEqual(values, StringComparer.Ordinal))
            {
                return;
            }
            lastValues = values;
            lastCurrent = current;

            var items = values.Select(v => new ComboBoxItem
            {
                Content = v.Length == 0
                    ? Loc.T("ui.defaultOption")
                    : spec.OptionsScope.Length > 0
                        ? Loc.Choice(spec.OptionsScope, v)
                        : ChoiceHub.Display(v),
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
        SubscribePropertyChanged(combo, model, (_, e) =>
        {
            if (e.PropertyName == property.Name)
                Reload();
        });

        if (spec.OptionsSource.Length > 0)
            SubscribeChoiceHub(combo, (_, _) => Reload());
        return combo;
    }

    private Control BuildNested(CfgObject model, PropertyInfo property, FieldSpec spec, int depth, string fieldPath)
    {
        var value = property.GetValue(model) as CfgObject;
        if (value is null)
            return UiKit.Text("(null)", "caption");
        var itemSpec = Schema.ForKey(spec.ObjectType ?? value.GetType().Name);
        var inner = BuildGroups(value, itemSpec, depth + 1, fieldPath);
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
            if (updating)
                return;
            var next = box.Text ?? "";
            if (next == ((string?)property.GetValue(model) ?? ""))
                return;
            property.SetValue(model, next);
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != property.Name)
                return;
            var value = (string?)property.GetValue(model) ?? "";
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });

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
            if (spec.OptionsSource == "files")
            {
                var browse = new Button { Content = Loc.T("ui.browseFile"), Classes = { "ghost" } };
                browse.Click += async (_, _) =>
                {
                    var top = TopLevel.GetTopLevel(browse);
                    if (top?.StorageProvider is null)
                        return;
                    try
                    {
                        var result = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                        {
                            Title = Loc.T("ui.browseFile"),
                            AllowMultiple = false,
                        });
                        if (result.Count > 0)
                            input.Text = result[0].TryGetLocalPath() ?? result[0].Path.ToString();
                    }
                    catch
                    {
                    }
                };
                inputRow.Children.Add(browse);
            }
        }
        inputRow.Children.Add(add);

        var isNotifying = list is INotifyCollectionChanged;

        void RefreshPicker()
        {
            if (picker is null)
                return;
            IEnumerable<string> raw = spec.OptionsSource switch
            {
                "libraryDomainSets" => ChoiceHub.Get("declaredDomainSets", Context)
                    .Concat(ChoiceHub.Get("libraryDomainSets", Context))
                    .Distinct(StringComparer.Ordinal),
                "libraryPrefixSets" => ChoiceHub.Get("declaredPrefixSets", Context)
                    .Concat(ChoiceHub.Get("libraryPrefixSets", Context))
                    .Distinct(StringComparer.Ordinal),
                _ => ChoiceHub.Get(spec.OptionsSource, Context),
            };
            var values = raw
                .Where(v => !list.Cast<object?>().Any(x => x?.ToString() == v))
                .ToList();
            picker.ItemsSource = values.Select(v => new ComboBoxItem { Content = ChoiceHub.Display(v), Tag = v }).ToList();
            picker.SelectedIndex = values.Count > 0 ? 0 : -1;
            add.IsEnabled = values.Count > 0;
        }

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
                        if (!isNotifying)
                            Rebuild();
                        ChoiceHub.Notify();
                    });
                    chips.Children.Add(chip);
                }
            }
            RefreshPicker();
        }

        void AddValue()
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
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                    number < 0 || (kind == FieldKind.PortList && number > 65535))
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
                if (!ConfigValidator.IsPrefix(value))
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
                    AutoDeclareRuleSet("domain", value);
                else if (spec.OptionsSource == "libraryPrefixSets")
                    AutoDeclareRuleSet("prefix", value);
            }

            if (picker is null)
                input.Text = "";
            model.RaiseAnyChanged();
            if (!isNotifying)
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
            SubscribeCollectionChanged(host, incc, (_, _) => Rebuild());
        if (picker is not null)
            SubscribeChoiceHub(picker, (_, _) => RefreshPicker());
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
            _ => spec.OptionsSource == "files" ? "/path/to/ca.pem" : "example.com",
        };

    private void AutoDeclareRuleSet(string kind, string name) =>
        AutoDeclareRuleSet(Context, kind, name);

    internal static bool AutoDeclareRuleSet(ConfigFile? cfg, string kind, string name)
    {
        if (cfg is null || string.IsNullOrWhiteSpace(name))
            return false;
        if (kind == "domain")
        {
            if (cfg.Router.DomainSets.Any(s => s.Name == name))
                return false;
            var info = RuleSetService.Find("domain", name);
            if (info is null)
                return false;
            cfg.Router.DomainSets.Add(new DomainSetConfig { Name = name, Type = info.DomainSetType, Path = info.Path });
        }
        else
        {
            if (cfg.Router.PrefixSets.Any(s => s.Name == name))
                return false;
            var info = RuleSetService.Find("prefix", name);
            if (info is null)
                return false;
            cfg.Router.PrefixSets.Add(new PrefixSetConfig { Name = name, Path = info.Path });
        }
        cfg.RaiseAnyChanged();
        ChoiceHub.Notify();
        return true;
    }

    // -----------------------------------------------------------------------
    // Object lists
    // -----------------------------------------------------------------------

    public Control BuildObjectCollection(CfgObject owner, IList list, string itemType, Func<CfgObject> factory, int depth = 0, string basePath = "")
    {
        var spec = new FieldSpec { ObjectType = itemType, Factory = factory };
        return BuildObjectListCore(owner, list, spec, depth, basePath);
    }

    private Control BuildObjectList(CfgObject model, PropertyInfo property, FieldSpec spec, int depth, string fieldPath)
    {
        return BuildObjectListCore(model, property.GetValue(model) as IList, spec, depth, fieldPath);
    }

    private Control BuildObjectListCore(CfgObject model, IList? list, FieldSpec spec, int depth, string basePath)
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

        var isNotifying = list is INotifyCollectionChanged;
        var suppressCollectionRebuild = false;
        var expanded = new HashSet<CfgObject>(ReferenceEqualityComparer.Instance);

        void Rebuild()
        {
            itemsHost.Children.Clear();
            var live = new HashSet<CfgObject>(ReferenceEqualityComparer.Instance);
            if (list.Count == 0)
            {
                expanded.Clear();
                itemsHost.Children.Add(UiKit.Empty("ui.emptyList"));
                return;
            }
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i] as CfgObject;
                if (item is null)
                    continue;
                live.Add(item);
                var itemSpecKey = spec.ObjectType ?? item.GetType().Name;
                var itemSpec = Schema.ForKey(itemSpecKey);
                var itemPath = string.IsNullOrEmpty(basePath) ? "" : $"{basePath}[{i.ToString(CultureInfo.InvariantCulture)}]";
                var card = BuildItemCard(model, list, item, itemSpec, i, depth, itemPath, Rebuild, isNotifying,
                    suppress => suppressCollectionRebuild = suppress, expanded);
                itemsHost.Children.Add(card);
            }
            expanded.IntersectWith(live);
        }

        void AddItem()
        {
            if (spec.Factory is null)
                return;
            var item = spec.Factory();
            ApplyDefaults(item, list);
            expanded.Add(item);
            list.Add(item);
            model.RaiseAnyChanged();
            if (!isNotifying)
                Rebuild();
            ChoiceHub.Notify();
        }

        add.Click += (_, _) => AddItem();
        Rebuild();

        var container = UiKit.Stack(8, header, itemsHost);
        if (list is INotifyCollectionChanged incc)
        {
            SubscribeCollectionChanged(container, incc, (_, _) =>
            {
                if (!suppressCollectionRebuild)
                    Rebuild();
            });
        }

        return container;
    }

    private Control BuildItemCard(
        CfgObject owner,
        IList list,
        CfgObject item,
        TypeSpec spec,
        int index,
        int depth,
        string itemPath,
        Action rebuild,
        bool isNotifying,
        Action<bool> setSuppress,
        HashSet<CfgObject> expanded)
    {
        var title = UiKit.Text(ItemTitle(item, index), null, size: 13);
        title.FontWeight = FontWeight.SemiBold;
        var modBadge = UiKit.Badge(Loc.T("ui.modifiedBadge"), "#D97706");
        modBadge.IsVisible = false;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleRow.Children.Add(title);
        titleRow.Children.Add(modBadge);
        var initialSub = ItemSubtitle(item);
        var subtitle = UiKit.Text(initialSub, "caption");
        subtitle.IsVisible = initialSub.Length > 0;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (spec.Key == "route")
        {
            var up = new Button { Content = "↑", Classes = { "link" } };
            up.IsEnabled = index > 0;
            up.Click += (_, _) => Move(list, index, index - 1, owner, rebuild, setSuppress);
            var down = new Button { Content = "↓", Classes = { "link" } };
            down.IsEnabled = index < list.Count - 1;
            down.Click += (_, _) => Move(list, index, index + 1, owner, rebuild, setSuppress);
            actions.Children.Add(up);
            actions.Children.Add(down);
        }
        var remove = new Button { Content = Loc.T("ui.remove"), Classes = { "dangerLink" } };
        remove.Click += async (_, _) =>
        {
            try
            {
                var top = TopLevel.GetTopLevel(remove);
                if (AppHost.Settings.ConfirmDestructiveActions && top is Window win)
                {
                    if (!await Dialogs.ConfirmAsync(win, Loc.T("ui.confirmDeleteTitle"), Loc.T("ui.removeItem")))
                        return;
                }
                expanded.Remove(item);
                list.Remove(item);
                owner.RaiseAnyChanged();
                if (!isNotifying)
                    rebuild();
                ChoiceHub.Notify();
            }
            catch (Exception ex)
            {
                Diag.Exception("FormBuilder.RemoveItem", ex);
            }
        };
        actions.Children.Add(remove);

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(titleRow);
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
        void EnsureDetailsBuilt()
        {
            if (built)
                return;
            try
            {
                detailsHost.Children.Add(new Border
                {
                    Padding = new Thickness(0, 6, 0, 0),
                    Child = BuildGroups(item, spec, depth + 1, itemPath),
                });
            }
            catch (Exception ex)
            {
                Diag.Exception("Expand item", ex);
                detailsHost.Children.Add(UiKit.Text(ex.Message, "caption", wrap: true));
            }
            built = true;
        }
        void SetExpanded(bool open)
        {
            if (open)
            {
                EnsureDetailsBuilt();
                expanded.Add(item);
            }
            else
            {
                expanded.Remove(item);
            }
            detailsHost.IsVisible = open;
            toggle.Content = Loc.T(open ? "ui.collapseItem" : "ui.editItem");
        }
        toggle.Click += (_, _) => SetExpanded(!detailsHost.IsVisible);
        if (expanded.Contains(item))
            SetExpanded(true);

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(head);
        content.Children.Add(UiKit.Separator());
        content.Children.Add(toggle);
        content.Children.Add(detailsHost);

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
        void RefreshHeader()
        {
            title.Text = ItemTitle(item, index);
            var sub = ItemSubtitle(item);
            subtitle.Text = sub;
            subtitle.IsVisible = sub.Length > 0;
        }
        SubscribePropertyChanged(border, item, (_, _) => RefreshHeader());
        if (item is ServerConfig or ClientGroupConfig)
            SubscribeChoiceHub(border, (_, _) => RefreshHeader());
        SubscribeRestartDiff(border, () =>
        {
            var modified = IsPathModified(itemPath);
            modBadge.IsVisible = modified;
            border.BorderBrush = new SolidColorBrush(modified ? Color.Parse("#F59E0B") : UiKit.BorderColor);
            border.BorderThickness = modified ? new Thickness(3, 1, 1, 1) : new Thickness(1);
        });
        return border;
    }

    private static void Move(IList list, int from, int to, CfgObject owner, Action rebuild, Action<bool> setSuppress)
    {
        if (to < 0 || to >= list.Count)
            return;
        setSuppress(true);
        try
        {
            var item = list[from];
            list.RemoveAt(from);
            list.Insert(to, item);
        }
        finally
        {
            setSuppress(false);
        }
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

    internal static string ItemSubtitle(CfgObject item) => item switch
    {
        ServerConfig s => FormatProtocolAddress(s.Protocol, FirstServerAddress(s)),
        ClientConfig c => FormatProtocolAddress(c.Protocol, FirstClientAddress(c)),
        TcpListenerConfig l => l.Network + " " + l.Address,
        UdpListenerConfig l => l.Network + " " + l.Address,
        UnixListenerConfig l => l.Network + " " + l.Address,
        ApiListenerConfig l => l.Network + " " + l.Address,
        ResolverConfig d => (d.Type.Length == 0 ? "plain" : d.Type) + (d.AddrPort.Length > 0 ? " · " + d.AddrPort : ""),
        RouteConfig r => (r.Client.Length > 0 ? r.Client : "?") + (r.Network.Length > 0 ? " · " + r.Network : ""),
        ClientGroupConfig g => $"TCP {g.Tcp.Clients.Count} · UDP {g.Udp.Clients.Count}",
        _ => "",
    };

    private static string FormatProtocolAddress(string protocol, string address) =>
        address.Length > 0 ? $"{protocol} · {address}" : protocol;

    private static string FirstServerAddress(ServerConfig s)
    {
        if (s.TcpListeners.Count > 0 && s.TcpListeners[0].Address.Length > 0)
            return s.TcpListeners[0].Address;
        if (s.UdpListeners.Count > 0 && s.UdpListeners[0].Address.Length > 0)
            return s.UdpListeners[0].Address;
        if (s.UnixListeners.Count > 0 && s.UnixListeners[0].Address.Length > 0)
            return s.UnixListeners[0].Address;
        return s.Listen;
    }

    private static string FirstClientAddress(ClientConfig c)
    {
        if (c.Endpoint.Length > 0)
            return c.Endpoint;
        if (c.TcpAddress.Length > 0)
            return c.TcpAddress;
        return c.UdpAddress;
    }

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
                c.Mtu = 1492;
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

    private Control BuildCustomSets(CfgObject model, string kind, string fieldPath)
    {
        var router = model as RouterConfig;
        if (router is null)
            return UiKit.Text("(router only)", "caption");

        var list = kind == "domain" ? (IList)router.DomainSets : router.PrefixSets;
        var isNotifying = list is INotifyCollectionChanged;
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
                var itemPath = string.IsNullOrEmpty(fieldPath) ? "" : $"{fieldPath}[{i.ToString(CultureInfo.InvariantCulture)}]";
                items.Children.Add(BuildSetRow(router, list, set, kind, itemPath, Rebuild, isNotifying));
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
                list.Add(new DomainSetConfig { Name = name, Type = available?.DomainSetType ?? "", Path = available?.Path ?? "" });
            }
            else
            {
                var usedNames = list.Cast<PrefixSetConfig>().Select(s => s.Name).ToHashSet();
                var available = RuleSetService.ForKind("prefix").FirstOrDefault(s => !usedNames.Contains(s.Name));
                var name = available?.Name ?? FormBuilder.UniqueName(list, "prefixes");
                list.Add(new PrefixSetConfig { Name = name, Path = available?.Path ?? "" });
            }
            router.RaiseAnyChanged();
            if (!isNotifying)
                Rebuild();
            ChoiceHub.Notify();
        };

        Rebuild();
        var container = UiKit.Stack(8, items, UiKit.Row(8, add));
        if (list is INotifyCollectionChanged incc)
            SubscribeCollectionChanged(container, incc, (_, _) => Rebuild());

        return container;
    }

    private Control BuildSetRow(RouterConfig router, IList list, CfgObject set, string kind, string itemPath, Action rebuild, bool isNotifying)
    {
        var nameBox = new TextBox { Text = GetName(set), Classes = { "field" } };
        var pathBox = new TextBox { Text = GetPath(set), Classes = { "field" } };
        var nameProp = set.GetType().GetProperty("Name")!;
        var pathProp = set.GetType().GetProperty("Path")!;
        var updating = false;

        nameBox.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var next = nameBox.Text ?? "";
            if (next == GetName(set))
                return;
            nameProp.SetValue(set, next);
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };
        pathBox.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var next = pathBox.Text ?? "";
            if (next == GetPath(set))
                return;
            pathProp.SetValue(set, next);
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };

        var library = new ComboBox { Classes = { "field" }, MinWidth = 140 };
        var libs = RuleSetService.ForKind(kind).Select(s => new ComboBoxItem { Content = s.Name, Tag = s }).ToList();
        library.ItemsSource = libs;
        var currentPath = pathBox.Text ?? "";
        var matched = libs.FirstOrDefault(i => i.Tag is RuleSetInfo info && string.Equals(info.Path, currentPath, StringComparison.OrdinalIgnoreCase));
        var lastLibrarySelection = matched;
        updating = true;
        if (matched is not null)
            library.SelectedItem = matched;
        updating = false;
        library.PlaceholderText = Loc.T("rules.catalog");
        ComboBox? typeComboRef = null;
        library.SelectionChanged += (_, _) =>
        {
            if (updating)
                return;
            var item = library.SelectedItem as ComboBoxItem;
            if (item is null || ReferenceEquals(item, lastLibrarySelection) || item.Tag is not RuleSetInfo info)
                return;
            lastLibrarySelection = item;
            var name = info.Name;
            var path = info.Path;
            var domainType = set is DomainSetConfig ? info.DomainSetType : null;
            if (name == GetName(set) && path == GetPath(set) &&
                (set is not DomainSetConfig existingDs || existingDs.Type == domainType))
            {
                return;
            }
            updating = true;
            nameBox.Text = name;
            pathBox.Text = path;
            if (set is DomainSetConfig ds && domainType is not null && typeComboRef?.ItemsSource is IEnumerable<ComboBoxItem> typeItemsList)
                typeComboRef.SelectedItem = typeItemsList.FirstOrDefault(t => (string?)t.Tag == domainType);
            updating = false;
            nameProp.SetValue(set, name);
            pathProp.SetValue(set, path);
            if (set is DomainSetConfig dsUpdate && domainType is not null)
                dsUpdate.Type = domainType;
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };

        var browse = new Button { Content = "…", Classes = { "ghost" } };
        browse.Click += async (_, _) =>
        {
            try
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
            }
            catch (Exception ex)
            {
                Diag.Exception("FormBuilder.BrowseSetFile", ex);
            }
        };

        var del = new Button { Content = Loc.T("ui.remove"), Classes = { "dangerLink" } };
        del.Click += async (_, _) =>
        {
            try
            {
                var top = TopLevel.GetTopLevel(del);
                if (AppHost.Settings.ConfirmDestructiveActions && top is Window win)
                {
                    if (!await Dialogs.ConfirmAsync(win, Loc.T("ui.confirmDeleteTitle"), Loc.T("ui.removeItem")))
                        return;
                }
                list.Remove(set);
                router.RaiseAnyChanged();
                if (!isNotifying)
                    rebuild();
                ChoiceHub.Notify();
            }
            catch (Exception ex)
            {
                Diag.Exception("FormBuilder.DeleteSet", ex);
            }
        };

        var first = set is DomainSetConfig
            ? new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto,Auto") }
            : new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto") };
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(library, 1);
        library.Margin = new Thickness(6, 0, 0, 0);
        first.Children.Add(nameBox);
        first.Children.Add(library);

        if (set is DomainSetConfig domainSet)
        {
            var typeCombo = new ComboBox { Classes = { "field" }, MinWidth = 96, Margin = new Thickness(6, 0, 0, 0) };
            typeComboRef = typeCombo;
            var typeItems = new[] { "", "text", "gob" }
                .Select(v => new ComboBoxItem { Content = Loc.Choice("domainSetType", v), Tag = v })
                .ToList();
            typeCombo.ItemsSource = typeItems;
            updating = true;
            typeCombo.SelectedItem = typeItems.FirstOrDefault(i => (string)i.Tag! == domainSet.Type) ?? typeItems[0];
            updating = false;
            typeCombo.SelectionChanged += (_, _) =>
            {
                if (updating)
                    return;
                if (typeCombo.SelectedItem is ComboBoxItem item && item.Tag is string t && domainSet.Type != t)
                {
                    domainSet.Type = t;
                    router.RaiseAnyChanged();
                }
            };
            Grid.SetColumn(typeCombo, 2);
            Grid.SetColumn(del, 3);
            first.Children.Add(typeCombo);
        }
        else
        {
            Grid.SetColumn(del, 2);
        }
        del.Margin = new Thickness(6, 0, 0, 0);
        first.Children.Add(del);

        var second = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(pathBox, 0);
        Grid.SetColumn(browse, 1);
        browse.Margin = new Thickness(6, 0, 0, 0);
        second.Children.Add(pathBox);
        second.Children.Add(browse);

        var rowStack = UiKit.Stack(5, first, second, UiKit.Separator());
        var rowWrap = new Border { Child = rowStack };
        SubscribeRestartDiff(rowWrap, () =>
        {
            var modified = IsPathModified(itemPath);
            if (modified)
            {
                rowWrap.BorderBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
                rowWrap.BorderThickness = new Thickness(3, 0, 0, 0);
                rowWrap.Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#2B2312") : Color.Parse("#FFFBEB"));
                rowWrap.CornerRadius = new CornerRadius(6);
                rowWrap.Padding = new Thickness(8, 5, 6, 2);
            }
            else
            {
                rowWrap.BorderBrush = null;
                rowWrap.BorderThickness = new Thickness(0);
                rowWrap.Background = null;
                rowWrap.CornerRadius = new CornerRadius(0);
                rowWrap.Padding = new Thickness(0);
            }
        });
        return rowWrap;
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
