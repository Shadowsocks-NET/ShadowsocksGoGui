using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
/// Builds editors for shadowsocks-go configuration objects from <see cref="Schema"/> and <see cref="CfgMetadata"/>.
/// Completely reflection-free and trim-safe; labels and help re-render instantly when the language changes.
/// </summary>
public sealed partial class FormBuilder
{
    private readonly bool _inlineHelp;
    private readonly List<Action> _unsubscribers = [];
    private readonly HashSet<Action> _activeDiffSyncs = [];
    private bool _diffEventsSubscribed;
    private bool _diffFlushScheduled;

    [GeneratedRegex(@"^(?:\d+(?:\.\d+)?(?:ns|us|µs|μs|ms|s|m|h))+$|^0$", RegexOptions.CultureInvariant)]
    private static partial Regex GoDurationRegex();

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
        _activeDiffSyncs.Clear();
        DetachDiffEvents();
    }

    private void EnsureDiffEventsSubscribed()
    {
        if (_diffEventsSubscribed)
            return;
        _diffEventsSubscribed = true;
        AppHost.RestartNeededChanged += OnRestartDiffChanged;
        AppHost.Core.StateChanged += OnRestartDiffChanged;
    }

    private void DetachDiffEvents()
    {
        if (!_diffEventsSubscribed)
            return;
        _diffEventsSubscribed = false;
        AppHost.RestartNeededChanged -= OnRestartDiffChanged;
        AppHost.Core.StateChanged -= OnRestartDiffChanged;
    }

    private void OnRestartDiffChanged(object? sender, EventArgs e)
    {
        if (_diffFlushScheduled)
            return;
        _diffFlushScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _diffFlushScheduled = false;
            if (_activeDiffSyncs.Count == 0)
                return;
            // Snapshot in case a sync modifies layout.
            var snapshot = _activeDiffSyncs.ToArray();
            foreach (var sync in snapshot)
                sync();
        });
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
        void Detach() => _activeDiffSyncs.Remove(sync);
        owner.AttachedToVisualTree += (_, _) =>
        {
            EnsureDiffEventsSubscribed();
            _activeDiffSyncs.Add(sync);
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
        AppHost.RunningConfigChangedPaths.Contains(path);

    private static string CombinePath(string basePath, string segment) =>
        string.IsNullOrEmpty(basePath) ? segment : basePath + "." + segment;

    // -----------------------------------------------------------------------
    // Groups
    // -----------------------------------------------------------------------

    public Control BuildGroups(CfgObject model, TypeSpec spec, int depth = 0, string basePath = "")
    {
        var host = new StackPanel { Spacing = 0 };
        var entries = new List<(GroupSpec Spec, Control Control)>(spec.Groups.Length);

        foreach (var group in spec.Groups)
        {
            var control = BuildGroup(model, group, spec.Key, depth, basePath);
            entries.Add((group, control));
            host.Children.Add(control);
        }

        void Sync()
        {
            foreach (var (gspec, control) in entries)
                control.IsVisible = gspec.Visible?.Invoke(model) ?? true;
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
            var modBadge = UiKit.Badge(Loc.T("ui.modifiedBadge"), UiKit.WarningSolidBrush);
            modBadge.IsVisible = false;
            var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            headerRow.Children.Add(headerText);
            headerRow.Children.Add(modBadge);

            var groupPaths = new List<string>(group.Fields.Length);
            foreach (var f in group.Fields)
            {
                if (CfgMetadata.FindField(model, f.Prop) is { } metaField)
                    groupPaths.Add(CombinePath(basePath, metaField.JsonName));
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
                for (var i = 0; i < groupPaths.Count; i++)
                {
                    if (IsPathModified(groupPaths[i]))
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
            if (IsFullWidth(field.Kind))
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
        var field = CfgMetadata.FindField(model, spec.Prop);
        if (field is null)
        {
            var missing = UiKit.Text($"Unknown property: {spec.Prop}", null, size: 12, wrap: true);
            missing.Foreground = UiKit.DangerSolidBrush;
            return missing;
        }

        var fieldPath = CombinePath(basePath, field.JsonName);
        var label = Loc.Label(spec.Prop);
        var help = Loc.Help(typeKey, spec.Prop);
        var editor = BuildEditor(model, field, spec, depth, fieldPath);
        var modBadge = UiKit.Badge(Loc.T("ui.modifiedBadge"), UiKit.WarningSolidBrush);
        modBadge.IsVisible = false;
        var panel = UiKit.FieldPanel(label, editor, help, field.Required, _inlineHelp, IsFullWidth(spec.Kind), modBadge);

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
                    wrap.BorderBrush = UiKit.AmberBorderBrush;
                    wrap.BorderThickness = new Thickness(3, 0, 0, 0);
                    wrap.Background = UiKit.ModifiedBgBrush;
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

    private Control BuildEditor(CfgObject model, CfgField field, FieldSpec spec, int depth, string fieldPath)
    {
        var kind = spec.Kind;
        if (kind == FieldKind.Text)
        {
            if (field.ValueKind == CfgValueKind.Bool)
                kind = FieldKind.Bool;
            else if (field.ValueKind is CfgValueKind.Int32 or CfgValueKind.UInt64)
                kind = FieldKind.Integer;
        }

        return kind switch
        {
            FieldKind.Text or FieldKind.MultilineText => BuildText(model, field, spec),
            FieldKind.Path => BuildPath(model, field, folder: false),
            FieldKind.Folder => BuildPath(model, field, folder: true),
            FieldKind.Integer => BuildInteger(model, field, spec),
            FieldKind.Mtu => BuildMtu(model, field, spec),
            FieldKind.Bool => BuildBool(model, field),
            FieldKind.Choice => BuildChoice(model, field, spec),
            FieldKind.Duration => BuildDuration(model, field),
            FieldKind.Psk => BuildPsk(model, field),
            FieldKind.Base64 => BuildBase64(model, field),
            FieldKind.Secret => BuildSecret(model, field),
            FieldKind.StringList or FieldKind.IntList or FieldKind.PrefixList or FieldKind.PortList or FieldKind.SecretList => BuildList(model, field, spec),
            FieldKind.Object => BuildNested(model, field, spec, depth, fieldPath),
            FieldKind.ObjectList or FieldKind.CertPemList => BuildObjectListCore(model, field.GetList(model), spec, depth, fieldPath),
            FieldKind.CustomDomainSets => BuildCustomSets(model, "domain", fieldPath),
            FieldKind.CustomPrefixSets => BuildCustomSets(model, "prefix", fieldPath),
            _ => BuildText(model, field, spec),
        };
    }

    // -----------------------------------------------------------------------
    // Scalar editors
    // -----------------------------------------------------------------------

    private Control BuildText(CfgObject model, CfgField field, FieldSpec spec)
    {
        var multiline = spec.Kind == FieldKind.MultilineText;
        var box = new TextBox
        {
            Text = field.GetString(model),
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
            if (next == field.GetString(model))
                return;
            field.SetString(model, next);
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = field.GetString(model);
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });
        return box;
    }

    private Control BuildSecret(CfgObject model, CfgField field)
    {
        var box = new TextBox
        {
            Text = field.GetString(model),
            Classes = { "field" },
            PlaceholderText = "••••••",
            PasswordChar = '●',
            FontFamily = UiKit.MonoFont,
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
            if (next == field.GetString(model))
                return;
            field.SetString(model, next);
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = field.GetString(model);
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

    private Control BuildInteger(CfgObject model, CfgField field, FieldSpec spec)
    {
        var isUnsigned = field.ValueKind == CfgValueKind.UInt64;
        string ReadFormatted() => isUnsigned
            ? field.GetULong(model).ToString(CultureInfo.InvariantCulture)
            : field.GetInt(model).ToString(CultureInfo.InvariantCulture);

        var box = new TextBox
        {
            Text = ReadFormatted(),
            Classes = { "field" },
            PlaceholderText = "0",
        };
        var updating = false;

        void Commit()
        {
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0)
            {
                if (isUnsigned) field.SetULong(model, 0);
                else field.SetInt(model, 0);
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
                field.SetULong(model, v);
            }
            else
            {
                if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ||
                    v < spec.Min || v > spec.Max)
                {
                    MarkError(box);
                    return;
                }
                field.SetInt(model, v);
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
                box.Text = ReadFormatted();
                updating = false;
            }
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = ReadFormatted();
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

    internal static readonly int[] MtuPresets = [0, 1500, 1492, 1480, 1452, 1440, 1420, 1400, 1280];

    private Control BuildMtu(CfgObject model, CfgField field, FieldSpec spec)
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
        int CurrentValue() => field.GetInt(model);

        void SyncFromModel(bool keepCustomOpen = false)
        {
            var current = CurrentValue();
            ComboBoxItem? matched = null;
            for (var i = 0; i < items.Count - 1; i++)
            {
                if (items[i].Tag is int p && p == current)
                {
                    matched = items[i];
                    break;
                }
            }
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
            if (updating || combo.SelectedItem is not ComboBoxItem item)
                return;
            if (item.Tag is int preset)
            {
                customBox.IsVisible = false;
                ClearError(customBox);
                if (CurrentValue() != preset)
                    field.SetInt(model, preset);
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
                    field.SetInt(model, 0);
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
                field.SetInt(model, v);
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
            if (e.PropertyName != field.ClrName)
                return;
            SyncFromModel(keepCustomOpen: customBox.IsFocused);
        });

        SyncFromModel();
        return UiKit.Stack(6, combo, customBox);
    }

    private Control BuildBool(CfgObject model, CfgField field)
    {
        var check = new CheckBox
        {
            IsChecked = field.GetBool(model),
            Classes = { "field" },
            Content = "",
        };
        var updating = false;
        check.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToggleButton.IsCheckedProperty || updating)
                return;
            field.SetBool(model, check.IsChecked == true);
        };
        SubscribePropertyChanged(check, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = field.GetBool(model);
            if (check.IsChecked == value)
                return;
            updating = true;
            check.IsChecked = value;
            updating = false;
        });
        return check;
    }

    private Control BuildDuration(CfgObject model, CfgField field)
    {
        var box = new TextBox
        {
            Text = field.GetString(model),
            PlaceholderText = "5m0s",
            Classes = { "field" },
        };
        var updating = false;
        box.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0 || GoDurationRegex().IsMatch(text))
            {
                field.SetString(model, text);
                ClearError(box);
            }
            else
            {
                MarkError(box);
            }
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = field.GetString(model);
            if (box.Text == value)
                return;
            updating = true;
            box.Text = value;
            updating = false;
        });
        return box;
    }

    private Control BuildBase64(CfgObject model, CfgField field)
    {
        var box = new TextBox
        {
            Text = field.GetString(model),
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
            field.SetString(model, (box.Text ?? "").Trim());
            UpdateStatus();
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = field.GetString(model);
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

    private Control BuildPsk(CfgObject model, CfgField field)
    {
        var box = new TextBox
        {
            Text = field.GetString(model),
            Classes = { "field" },
            PlaceholderText = "base64…",
            PasswordChar = '●',
            FontFamily = UiKit.MonoFont,
        };
        var gen = new Button { Content = Loc.T("ui.generate"), Classes = { "ghost" } };
        var reveal = new Button { Content = Loc.T("ui.show"), Classes = { "ghost" } };
        reveal.Click += (_, _) =>
        {
            var hidden = box.PasswordChar != '\0';
            box.PasswordChar = hidden ? '\0' : '●';
            reveal.Content = Loc.T(hidden ? "ui.hide" : "ui.show");
        };
        gen.Click += (_, _) => box.Text = PskUtil.Generate(GetProtocol(model));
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
            field.SetString(model, (box.Text ?? "").Trim());
            UpdateStatus();
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName == field.ClrName)
            {
                var value = field.GetString(model);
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

    private static string GetProtocol(CfgObject model) => model switch
    {
        ServerConfig s => s.Protocol,
        ClientConfig c => c.Protocol,
        _ => PskUtil.Aes128,
    };

    private Control BuildChoice(CfgObject model, CfgField field, FieldSpec spec)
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
            var current = field.GetString(model);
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

            var items = new List<ComboBoxItem>(values.Count);
            ComboBoxItem? selectedItem = null;
            foreach (var v in values)
            {
                var item = new ComboBoxItem
                {
                    Content = v.Length == 0
                        ? Loc.T("ui.defaultOption")
                        : spec.OptionsScope.Length > 0
                            ? Loc.Choice(spec.OptionsScope, v)
                            : ChoiceHub.Display(v),
                    Tag = v,
                };
                if (v == current)
                    selectedItem = item;
                items.Add(item);
            }

            updating = true;
            combo.ItemsSource = items;
            combo.SelectedItem = selectedItem;
            updating = false;
        }

        Reload();
        combo.SelectionChanged += (_, _) =>
        {
            if (updating || combo.SelectedItem is not ComboBoxItem item)
                return;
            var value = item.Tag as string ?? "";
            if (value == field.GetString(model))
                return;
            field.SetString(model, value);
            ChoiceHub.Notify();
        };
        SubscribePropertyChanged(combo, model, (_, e) =>
        {
            if (e.PropertyName == field.ClrName)
                Reload();
        });

        if (spec.OptionsSource.Length > 0)
            SubscribeChoiceHub(combo, (_, _) => Reload());
        return combo;
    }

    private Control BuildNested(CfgObject model, CfgField field, FieldSpec spec, int depth, string fieldPath)
    {
        var value = field.GetObject(model);
        if (value is null)
            return UiKit.Text("(null)", "caption");
        var itemSpec = spec.ObjectType is not null ? Schema.ForKey(spec.ObjectType) : Schema.For(value.GetType());
        var inner = BuildGroups(value, itemSpec, depth + 1, fieldPath);
        return new Border
        {
            Child = inner,
            Padding = new Thickness(12, 10, 12, 2),
            CornerRadius = new CornerRadius(8),
            Background = UiKit.SubtleBgBrush,
            BorderBrush = UiKit.BorderBrush,
            BorderThickness = new Thickness(1),
        };
    }

    // -----------------------------------------------------------------------
    // Path pickers
    // -----------------------------------------------------------------------

    private Control BuildPath(CfgObject model, CfgField field, bool folder)
    {
        var box = new TextBox
        {
            Text = field.GetString(model),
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
            if (next == field.GetString(model))
                return;
            field.SetString(model, next);
        };
        SubscribePropertyChanged(box, model, (_, e) =>
        {
            if (e.PropertyName != field.ClrName)
                return;
            var value = field.GetString(model);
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

    private Control BuildList(CfgObject model, CfgField field, FieldSpec spec)
    {
        var list = field.GetList(model);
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
        input.TextChanged += (_, _) => ClearError(input);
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
            var existing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in list)
            {
                if (item?.ToString() is { } s)
                    existing.Add(s);
            }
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
            var items = new List<ComboBoxItem>();
            foreach (var v in raw)
            {
                if (!existing.Contains(v))
                    items.Add(new ComboBoxItem { Content = ChoiceHub.Display(v), Tag = v });
            }
            picker.ItemsSource = items;
            picker.SelectedIndex = items.Count > 0 ? 0 : -1;
            add.IsEnabled = items.Count > 0;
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
            string? rawValue = picker is not null
                ? (picker.SelectedItem as ComboBoxItem)?.Tag as string
                : (input.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(rawValue))
                return;

            var kind = spec.Kind;
            var allowBatch = picker is null && kind is FieldKind.IntList or FieldKind.PortList or FieldKind.PrefixList or FieldKind.StringList && spec.OptionsSource != "files";
            var tokens = allowBatch
                ? rawValue.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [rawValue];
            if (tokens.Length == 0)
                return;

            var addedAny = false;
            if (kind is FieldKind.IntList or FieldKind.PortList)
            {
                var parsed = new List<int>(tokens.Length);
                foreach (var token in tokens)
                {
                    if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                        number < 0 || (kind == FieldKind.PortList && number > 65535))
                    {
                        MarkError(input);
                        return;
                    }
                    parsed.Add(number);
                }
                ClearError(input);
                foreach (var number in parsed)
                {
                    if (!list.Contains(number))
                    {
                        list.Add(number);
                        addedAny = true;
                    }
                }
            }
            else if (kind == FieldKind.PrefixList)
            {
                foreach (var token in tokens)
                {
                    if (!ConfigValidator.IsPrefix(token))
                    {
                        MarkError(input);
                        return;
                    }
                }
                ClearError(input);
                foreach (var token in tokens)
                {
                    if (!list.Contains(token))
                    {
                        list.Add(token);
                        addedAny = true;
                    }
                }
            }
            else
            {
                foreach (var token in tokens)
                {
                    if (list.Contains(token))
                        continue;
                    list.Add(token);
                    addedAny = true;
                    if (spec.OptionsSource == "libraryDomainSets")
                        AutoDeclareRuleSet("domain", token);
                    else if (spec.OptionsSource == "libraryPrefixSets")
                        AutoDeclareRuleSet("prefix", token);
                }
            }

            if (picker is null)
                input.Text = "";
            if (!addedAny)
                return;
            model.RaiseAnyChanged();
            if (!isNotifying)
                Rebuild();
            ChoiceHub.Notify();
        }

        add.Click += (_, _) => AddValue();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                AddValue();
                e.Handled = true;
            }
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
            FieldKind.PrefixList => "1.1.1.1/32, 10.0.0.0/8",
            FieldKind.PortList => "80, 443",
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
            foreach (var s in cfg.Router.DomainSets)
                if (s.Name == name)
                    return false;
            var info = RuleSetService.Find("domain", name);
            if (info is null)
                return false;
            cfg.Router.DomainSets.Add(new DomainSetConfig { Name = name, Type = info.DomainSetType, Path = info.Path });
        }
        else
        {
            foreach (var s in cfg.Router.PrefixSets)
                if (s.Name == name)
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
                if (list[i] is not CfgObject item)
                    continue;
                live.Add(item);
                var itemSpec = spec.ObjectType is not null ? Schema.ForKey(spec.ObjectType) : Schema.For(item.GetType());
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
        var modBadge = UiKit.Badge(Loc.T("ui.modifiedBadge"), UiKit.WarningSolidBrush);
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
            var up = new Button { Content = "↑", Classes = { "link" }, IsEnabled = index > 0 };
            UiKit.SetTip(up, Loc.T("ui.moveUp"));
            up.Click += (_, _) => Move(list, index, index - 1, owner, rebuild, setSuppress);
            var down = new Button { Content = "↓", Classes = { "link" }, IsEnabled = index < list.Count - 1 };
            UiKit.SetTip(down, Loc.T("ui.moveDown"));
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
            Background = UiKit.ItemBgBrush,
            BorderBrush = UiKit.BorderBrush,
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
            border.BorderBrush = modified ? UiKit.AmberBorderBrush : UiKit.BorderBrush;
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
        var preferred = item switch
        {
            ServerConfig s => s.Name,
            ClientConfig c => c.Name,
            ClientGroupConfig g => g.Name,
            ResolverConfig r => r.Name,
            RouteConfig rt => rt.Name,
            DomainSetConfig ds => ds.Name,
            PrefixSetConfig ps => ps.Name,
            CertListConfig cl => cl.Name,
            X509PoolConfig xp => xp.Name,
            UserInfo u => u.Username,
            TcpListenerConfig tl => tl.Address,
            UdpListenerConfig ul => ul.Address,
            UnixListenerConfig xl => xl.Address,
            ApiListenerConfig al => al.Address,
            CertConfig cc => cc.CertPath,
            _ => null,
        };
        if (!string.IsNullOrWhiteSpace(preferred))
            return preferred;

        return item switch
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
                    var usedAddresses = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var sibling in siblings)
                    {
                        if (sibling is ServerConfig other)
                        {
                            foreach (var t in other.TcpListeners)
                                usedAddresses.Add(t.Address);
                        }
                    }
                    var port = 1080;
                    var address = "127.0.0.1:1080";
                    while (usedAddresses.Contains(address))
                    {
                        port++;
                        address = "127.0.0.1:" + port;
                    }
                    s.TcpListeners.Add(new TcpListenerConfig { Network = "tcp", Address = address });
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
        var existing = new HashSet<string>(siblings.Count, StringComparer.Ordinal);
        foreach (var sibling in siblings)
        {
            var n = sibling switch
            {
                ServerConfig s => s.Name,
                ClientConfig c => c.Name,
                ClientGroupConfig g => g.Name,
                ResolverConfig r => r.Name,
                RouteConfig rt => rt.Name,
                DomainSetConfig ds => ds.Name,
                PrefixSetConfig ps => ps.Name,
                CertListConfig cl => cl.Name,
                X509PoolConfig xp => xp.Name,
                _ => null,
            };
            if (!string.IsNullOrEmpty(n))
                existing.Add(n);
        }
        if (!existing.Contains(baseName))
            return baseName;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName}-{i}";
            if (!existing.Contains(candidate))
                return candidate;
        }
        return $"{baseName}-{Guid.NewGuid().ToString("N").AsSpan().Slice(0, 4)}";
    }

    // -----------------------------------------------------------------------
    // Rule set declarations (router.domainSets / prefixSets)
    // -----------------------------------------------------------------------

    private Control BuildCustomSets(CfgObject model, string kind, string fieldPath)
    {
        if (model is not RouterConfig router)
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
                if (list[i] is not CfgObject set)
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
                var used = new HashSet<string>(router.DomainSets.Count, StringComparer.Ordinal);
                foreach (var s in router.DomainSets) used.Add(s.Name);
                var available = RuleSetService.ForKind("domain").FirstOrDefault(s => !used.Contains(s.Name));
                var name = available?.Name ?? UniqueName(list, "domains");
                list.Add(new DomainSetConfig { Name = name, Type = available?.DomainSetType ?? "", Path = available?.Path ?? "" });
            }
            else
            {
                var usedNames = new HashSet<string>(router.PrefixSets.Count, StringComparer.Ordinal);
                foreach (var s in router.PrefixSets) usedNames.Add(s.Name);
                var available = RuleSetService.ForKind("prefix").FirstOrDefault(s => !usedNames.Contains(s.Name));
                var name = available?.Name ?? UniqueName(list, "prefixes");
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
        string GetSetName() => set is DomainSetConfig ds ? ds.Name : set is PrefixSetConfig ps ? ps.Name : "";
        string GetSetPath() => set is DomainSetConfig ds ? ds.Path : set is PrefixSetConfig ps ? ps.Path : "";
        void SetSetName(string value)
        {
            if (set is DomainSetConfig ds) ds.Name = value;
            else if (set is PrefixSetConfig ps) ps.Name = value;
        }
        void SetSetPath(string value)
        {
            if (set is DomainSetConfig ds) ds.Path = value;
            else if (set is PrefixSetConfig ps) ps.Path = value;
        }

        var nameBox = new TextBox { Text = GetSetName(), Classes = { "field" } };
        var pathBox = new TextBox { Text = GetSetPath(), Classes = { "field" } };
        var updating = false;

        nameBox.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var next = nameBox.Text ?? "";
            if (next == GetSetName())
                return;
            SetSetName(next);
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };
        pathBox.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            var next = pathBox.Text ?? "";
            if (next == GetSetPath())
                return;
            SetSetPath(next);
            router.RaiseAnyChanged();
            ChoiceHub.Notify();
        };

        var library = new ComboBox { Classes = { "field" }, MinWidth = 140 };
        var libSets = RuleSetService.ForKind(kind);
        var libs = new List<ComboBoxItem>(libSets.Count);
        ComboBoxItem? matched = null;
        var currentPath = pathBox.Text ?? "";
        foreach (var s in libSets)
        {
            var item = new ComboBoxItem { Content = s.Name, Tag = s };
            if (matched is null && string.Equals(s.Path, currentPath, StringComparison.OrdinalIgnoreCase))
                matched = item;
            libs.Add(item);
        }
        library.ItemsSource = libs;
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
            if (library.SelectedItem is not ComboBoxItem item || ReferenceEquals(item, lastLibrarySelection) || item.Tag is not RuleSetInfo info)
                return;
            lastLibrarySelection = item;
            var name = info.Name;
            var path = info.Path;
            var domainType = set is DomainSetConfig ? info.DomainSetType : null;
            if (name == GetSetName() && path == GetSetPath() &&
                (set is not DomainSetConfig existingDs || existingDs.Type == domainType))
            {
                return;
            }
            updating = true;
            nameBox.Text = name;
            pathBox.Text = path;
            if (set is DomainSetConfig && domainType is not null && typeComboRef?.ItemsSource is IEnumerable<ComboBoxItem> typeItemsList)
                typeComboRef.SelectedItem = typeItemsList.FirstOrDefault(t => (string?)t.Tag == domainType);
            updating = false;
            SetSetName(name);
            SetSetPath(path);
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
            string[] typeValues = ["", "text", "gob"];
            var typeItems = new List<ComboBoxItem>(typeValues.Length);
            ComboBoxItem? selectedType = null;
            foreach (var v in typeValues)
            {
                var ti = new ComboBoxItem { Content = Loc.Choice("domainSetType", v), Tag = v };
                if (v == domainSet.Type)
                    selectedType = ti;
                typeItems.Add(ti);
            }
            typeCombo.ItemsSource = typeItems;
            updating = true;
            typeCombo.SelectedItem = selectedType ?? typeItems[0];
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
                rowWrap.BorderBrush = UiKit.AmberBorderBrush;
                rowWrap.BorderThickness = new Thickness(3, 0, 0, 0);
                rowWrap.Background = UiKit.ModifiedBgBrush;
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

    // -----------------------------------------------------------------------
    // Styling helpers
    // -----------------------------------------------------------------------

    internal static void MarkError(TextBox box) => box.BorderBrush = UiKit.DangerSolidBrush;

    internal static void ClearError(TextBox box) => box.ClearValue(TextBox.BorderBrushProperty);
}
