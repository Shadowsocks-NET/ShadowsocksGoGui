using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui.Pages;

/// <summary>Subscription links, downloaded nodes, and one-click import into a profile.</summary>
public sealed class SubscriptionsPage : UserControl, IDisposable
{
    private readonly StackPanel _listHost = new() { Spacing = 2 };
    private readonly StackPanel _nodesHost = new() { Spacing = 4 };
    private readonly TextBlock _detailTitle = UiKit.Text("", null, size: 18);
    private readonly TextBlock _detailMeta = UiKit.Text("", "caption", wrap: true);
    private readonly StackPanel _detailMetaHost = new() { Spacing = 3 };
    private readonly TextBlock _status = UiKit.Text("", "caption", wrap: true);
    private readonly ComboBox _targetCombo = new() { MinWidth = 200, Classes = { "field" } };
    private readonly Button _addButton;
    private readonly Button _addGroupButton;
    private string? _selectedId;
    private bool _busy;

    public SubscriptionsPage()
    {
        _addButton = UiKit.Button("subs.addNodes", () => AddNodes(false), "primary");
        _addGroupButton = UiKit.Button("subs.addNodesGroup", () => AddNodes(true), "ghost");

        var listCard = new Border { Width = 350, Margin = new Thickness(0, 0, 14, 0), Padding = new Thickness(14) };
        listCard.Classes.Add("card");
        var left = new StackPanel { Spacing = 8 };
        left.Children.Add(UiKit.Key("subs.title", "sectionTitle"));
        left.Children.Add(UiKit.Caption(Loc.T("subs.noteLegacy")));
        left.Children.Add(new ScrollViewer { Content = _listHost, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var leftActions = new WrapPanel();
        leftActions.Children.Add(Pad(UiKit.Button("subs.add", () => _ = AddAsync(), "primary")));
        leftActions.Children.Add(Pad(UiKit.Button("subs.updateAll", () => _ = UpdateAllAsync(), "ghost")));
        left.Children.Add(leftActions);
        listCard.Child = left;

        _detailTitle.FontWeight = FontWeight.SemiBold;
        var detailHeader = new StackPanel { Spacing = 2 };
        detailHeader.Children.Add(_detailTitle);
        detailHeader.Children.Add(_detailMetaHost);

        var importRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        importRow.Children.Add(Pad(UiKit.Key("subs.targetProfile", "fieldLabel")));
        importRow.Children.Add(Pad(_targetCombo));
        importRow.Children.Add(Pad(_addButton));
        importRow.Children.Add(Pad(_addGroupButton));
        importRow.Children.Add(Pad(UiKit.Button("subs.createProfile", () => CreateProfile(), "link")));

        var right = UiKit.Card(UiKit.Stack(8,
            detailHeader,
            importRow,
            UiKit.Separator(),
            new ScrollViewer { Content = _nodesHost, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }));

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(listCard, 0);
        Grid.SetColumn(right, 1);
        columns.Children.Add(listCard);
        columns.Children.Add(right);

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(UiKit.PageHeader("subs.title", "subs.subtitle"));
        root.Children.Add(_status);
        root.Children.Add(columns);
        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };

        SubscriptionService.Changed += OnChanged;
        AppHost.ProfilesChanged += OnProfilesChanged;
        AppHost.ProfileChanged += OnProfilesChanged;
        ReloadTargets();
        Rebuild();
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    private static Control Pad(Control c)
    {
        c.Margin = new Thickness(0, 0, 8, 4);
        return c;
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Rebuild);

    private void OnProfilesChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(ReloadTargets);

    private void ReloadTargets()
    {
        var current = _targetCombo.SelectedItem as string;
        var names = AppHost.Profiles().Where(p => !p.IsBroken).Select(p => p.Name).ToList();
        _targetCombo.ItemsSource = names;
        _targetCombo.SelectedItem = current is not null && names.Contains(current)
            ? current
            : AppHost.CurrentProfileName is { } c && names.Contains(c) ? c : names.FirstOrDefault();
    }

    // -----------------------------------------------------------------------
    // Subscription list
    // -----------------------------------------------------------------------

    private void Rebuild()
    {
        var subs = SubscriptionService.All();
        if (SubscriptionService.LoadError.Length > 0)
        {
            _status.Text = SubscriptionService.LoadError;
            _status.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
        }
        else
        {
            _status.ClearValue(TextBlock.ForegroundProperty);
        }
        if (_selectedId is null || subs.All(s => s.Id != _selectedId))
            _selectedId = subs.FirstOrDefault()?.Id;

        _listHost.Children.Clear();
        foreach (var sub in subs)
        {
            var selected = sub.Id == _selectedId;
            var title = new StackPanel { Spacing = 1 };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var name = UiKit.Text(sub.Name, null, size: 13);
            name.FontWeight = FontWeight.SemiBold;
            row.Children.Add(name);
            row.Children.Add(UiKit.Badge($"{sub.SupportedCount}/{sub.Nodes.Count}", sub.SupportedCount > 0 ? "#16A34A" : "#D97706"));
            title.Children.Add(row);
            title.Children.Add(UiKit.Caption(sub.LastUpdated is null
                ? Loc.T("subs.noNodes")
                : Loc.F("subs.lastUpdated") + " " + sub.LastUpdated.Value.ToString("yyyy-MM-dd HH:mm")));

            var card = new Border
            {
                Child = title,
                Padding = new Thickness(10, 8),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(selected ? (UiKit.IsDark ? Color.Parse("#1B2A44") : Color.Parse("#E8EFFE")) : Colors.Transparent),
                BorderBrush = new SolidColorBrush(selected ? (UiKit.IsDark ? Color.Parse("#3B6FD4") : Color.Parse("#B9CFF9")) : Colors.Transparent),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 2),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            card.PointerPressed += (_, _) =>
            {
                _selectedId = sub.Id;
                Rebuild();
            };
            _listHost.Children.Add(card);
        }

        var actions = new WrapPanel();
        var selectedSub = subs.FirstOrDefault(s => s.Id == _selectedId);
        if (selectedSub is not null)
        {
            actions.Children.Add(Pad(UiKit.Button("subs.update", () => _ = UpdateAsync(selectedSub), "link")));
            actions.Children.Add(Pad(UiKit.Button("ui.edit", () => _ = EditAsync(selectedSub), "link")));
            actions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteAsync(selectedSub), "link")));
        }
        if (actions.Children.Count > 0)
            _listHost.Children.Add(actions);

        RebuildDetails(selectedSub);
    }

    private void RebuildDetails(SubscriptionInfo? sub)
    {
        _nodesHost.Children.Clear();
        _addButton.IsEnabled = sub is not null && sub.Nodes.Any(n => n.Supported);
        _addGroupButton.IsEnabled = _addButton.IsEnabled;

        if (sub is null)
        {
            _detailTitle.Text = Loc.T("subs.title");
            _detailMetaHost.Children.Clear();
            _detailMeta.Text = Loc.T("subs.subtitle");
            _detailMetaHost.Children.Add(_detailMeta);
            _nodesHost.Children.Add(UiKit.Empty("subs.noNodes"));
            return;
        }

        _detailTitle.Text = sub.Name;
        _detailMetaHost.Children.Clear();

        var urlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var urlText = UiKit.Text(PrivacyText.RedactUrl(sub.Url), "mono", size: 11.5, wrap: true);
        var revealed = false;
        var toggle = UiKit.RawButton(Loc.T("ui.show"), () => { });
        toggle.Classes.Add("link");
        toggle.Click += (_, _) =>
        {
            revealed = !revealed;
            urlText.Text = revealed ? sub.Url : PrivacyText.RedactUrl(sub.Url);
            toggle.Content = Loc.T(revealed ? "ui.hide" : "ui.show");
        };
        urlRow.Children.Add(urlText);
        urlRow.Children.Add(toggle);
        _detailMetaHost.Children.Add(urlRow);
        _detailMetaHost.Children.Add(UiKit.Caption(Loc.T("subs.urlHidden")));

        if (sub.LastError.Length > 0)
        {
            _detailMeta.Text = PrivacyText.Scrub(sub.Url, sub.LastError);
            _detailMeta.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
            _detailMetaHost.Children.Add(_detailMeta);
        }

        if (sub.Nodes.Count == 0)
        {
            _nodesHost.Children.Add(UiKit.Empty("subs.noNodes"));
            return;
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,1.1*,1.6*,Auto") };
        for (var i = 0; i < 5; i++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        AddHeader(grid, 0, "subs.nodeName");
        AddHeader(grid, 1, "subs.method");
        AddHeader(grid, 2, "subs.server");
        AddHeader(grid, 3, "ui.info");

        var row = 1;
        foreach (var node in sub.Nodes)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = UiKit.Text(node.Name, null, size: 12, wrap: true);
            Set(grid, name, row, 0);
            var method = UiKit.Text(node.Method, "mono", size: 11.5, wrap: true);
            Set(grid, method, row, 1);
            var endpoint = UiKit.Text(node.Endpoint, "mono", size: 11.5, wrap: true);
            Set(grid, endpoint, row, 2);
            if (node.Supported)
                Set(grid, UiKit.Badge(Loc.T("ui.yes"), "#16A34A"), row, 3);
            else
                Set(grid, UiKit.Badge(Loc.T("subs.unsupported"), "#DC2626"), row, 3);

            if (!node.Supported && node.Note.Length > 0)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var note = UiKit.Text(node.Note, "caption", wrap: true);
                Set(grid, note, row + 1, 0);
                Grid.SetColumnSpan(note, 4);
                row++;
            }
            row++;
        }
        _nodesHost.Children.Add(grid);
    }

    private static void AddHeader(Grid grid, int column, string key)
    {
        var tb = UiKit.Text(key.Length == 0 ? "" : Loc.T(key), "caption");
        Grid.SetRow(tb, 0);
        Grid.SetColumn(tb, column);
        grid.Children.Add(tb);
    }

    private static void Set(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        control.Margin = new Thickness(0, 3, 8, 3);
        grid.Children.Add(control);
    }

    // -----------------------------------------------------------------------
    // Actions
    // -----------------------------------------------------------------------

    private async Task AddAsync()
    {
        if (Window is null)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        var result = await Dialogs.SubscriptionAsync(Window, "dialog.addSubscription");
        if (result is null)
            return;
        if (!SafeHttp.TryParseHttps(result.Value.Url, out _, out _))
        {
            _status.Text = Loc.T("subs.httpsOnly");
            return;
        }
        var info = SubscriptionService.Add(result.Value.Name, result.Value.Url);
        if (info is null)
        {
            _status.Text = SubscriptionService.SaveError;
            Rebuild();
            return;
        }
        _selectedId = info.Id;
        _status.Text = Loc.T("ui.loading");
        var (ok, message) = await SubscriptionService.UpdateAsync(info);
        _status.Text = ok ? message : Loc.F("rules.downloadFailed", message);
        Rebuild();
    }

    private async Task UpdateAsync(SubscriptionInfo info)
    {
        if (_busy)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        _busy = true;
        _status.Text = Loc.F("subs.updating", info.Name);
        try
        {
            var (ok, message) = await SubscriptionService.UpdateAsync(info);
            _status.Text = ok ? message : Loc.F("rules.downloadFailed", message);
        }
        finally
        {
            _busy = false;
        }
        _selectedId = info.Id;
        Rebuild();
    }

    private async Task UpdateAllAsync()
    {
        if (_busy)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        _busy = true;
        var okCount = 0;
        var failCount = 0;
        foreach (var info in SubscriptionService.All())
        {
            _status.Text = Loc.F("subs.updating", info.Name);
            var (ok, _) = await SubscriptionService.UpdateAsync(info);
            if (ok) okCount++; else failCount++;
        }
        _status.Text = Loc.F("rules.downloadAllDone", okCount, failCount);
        _busy = false;
        Rebuild();
    }

    private async Task EditAsync(SubscriptionInfo info)
    {
        if (Window is null)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        var result = await Dialogs.SubscriptionAsync(Window, "dialog.editSubscription", info.Name, info.Url);
        if (result is null)
            return;
        if (!SafeHttp.TryParseHttps(result.Value.Url, out _, out _))
        {
            _status.Text = Loc.T("subs.httpsOnly");
            return;
        }

        var oldName = info.Name;
        var oldUrl = info.Url;
        info.Name = result.Value.Name;
        info.Url = result.Value.Url;
        if (!SubscriptionService.Save())
        {
            info.Name = oldName;
            info.Url = oldUrl;
            _status.Text = SubscriptionService.SaveError;
            Rebuild();
            return;
        }
        Rebuild();
    }

    private async Task DeleteAsync(SubscriptionInfo info)
    {
        if (Window is null)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        if (AppHost.Settings.ConfirmDestructiveActions)
        {
            if (!await Dialogs.ConfirmAsync(Window, Loc.T("ui.confirmDeleteTitle"), Loc.F("subs.deleteConfirm", info.Name)))
                return;
        }
        if (!SubscriptionService.Delete(info))
        {
            _status.Text = SubscriptionService.SaveError;
            Rebuild();
            return;
        }
        _selectedId = null;
        Rebuild();
    }

    private void AddNodes(bool createGroup)
    {
        if (_targetCombo.SelectedItem is not string target || _selectedId is null)
            return;
        var info = SubscriptionService.All().FirstOrDefault(s => s.Id == _selectedId);
        if (info is null)
            return;
        try
        {
            var added = SubscriptionService.AddNodesToProfile(target, info.Nodes, createGroup);
            if (target == AppHost.CurrentProfileName)
                AppHost.ReloadCurrent();
            AppHost.NotifyProfilesChanged();
            _status.Text = Loc.F("subs.addedResult", added.Count);
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    private void CreateProfile()
    {
        if (_selectedId is null)
            return;
        var info = SubscriptionService.All().FirstOrDefault(s => s.Id == _selectedId);
        if (info is null)
            return;
        var name = ProfileStore.UniqueName(info.Name);
        var created = SubscriptionService.CreateProfileFromSubscription(info, name);
        AppHost.NotifyProfilesChanged();
        AppHost.SelectProfile(created, force: true);
        _status.Text = Loc.F("subs.profileCreated", created);
    }

    public void Dispose()
    {
        SubscriptionService.Changed -= OnChanged;
        AppHost.ProfilesChanged -= OnProfilesChanged;
        AppHost.ProfileChanged -= OnProfilesChanged;
    }
}
