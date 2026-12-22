using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui.Pages;

/// <summary>Subscription links, downloaded nodes, and one-click import into a profile.</summary>
public sealed class SubscriptionsPage : UserControl, IDisposable
{
    private readonly StackPanel _listHost = new() { Spacing = 2 };
    private readonly TextBox _nodeFilterBox = new() { Width = 240, Classes = { "field" } };
    private readonly ListBox _nodesList;
    private readonly Control _emptyNodes;
    private readonly Grid _nodesTableHeader;
    private readonly TextBlock _detailTitle = UiKit.Text("", null, size: 18);
    private readonly TextBlock _detailMeta = UiKit.Text("", "caption", wrap: true);
    private readonly StackPanel _detailMetaHost = new() { Spacing = 3 };
    private readonly TextBlock _status = UiKit.Text("", "caption", wrap: true);
    private readonly ComboBox _targetCombo = new() { MinWidth = 200, Classes = { "field" } };
    private readonly Button _addSubButton;
    private readonly Button _updateAllButton;
    private readonly Button _addButton;
    private readonly Button _addGroupButton;
    private SubscriptionInfo? _currentSub;
    private string? _selectedId;
    private bool _busy;
    private bool _disposed;

    public SubscriptionsPage()
    {
        _addSubButton = UiKit.Button("subs.add", () => _ = AddAsync(), "primary");
        _updateAllButton = UiKit.Button("subs.updateAll", () => _ = UpdateAllAsync(), "ghost");
        _addButton = UiKit.Button("subs.addNodes", () => AddNodes(false), "primary");
        _addGroupButton = UiKit.Button("subs.addNodesGroup", () => AddNodes(true), "ghost");
        _emptyNodes = UiKit.Empty("subs.noNodes");

        var listCard = new Border { Width = 350, Margin = new Thickness(0, 0, 14, 0), Padding = new Thickness(14) };
        listCard.Classes.Add("card");
        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        var leftTitle = UiKit.Key("subs.title", "sectionTitle");
        var leftNote = UiKit.Caption(Loc.T("subs.noteLegacy"));
        leftNote.Margin = new Thickness(0, 4, 0, 8);
        var listScroll = new ScrollViewer
        {
            Content = _listHost,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var leftActions = new WrapPanel();
        leftActions.Children.Add(Pad(_addSubButton));
        leftActions.Children.Add(Pad(_updateAllButton));
        Grid.SetRow(leftTitle, 0);
        Grid.SetRow(leftNote, 1);
        Grid.SetRow(listScroll, 2);
        Grid.SetRow(leftActions, 3);
        left.Children.Add(leftTitle);
        left.Children.Add(leftNote);
        left.Children.Add(listScroll);
        left.Children.Add(leftActions);
        listCard.Child = left;

        _detailTitle.FontWeight = FontWeight.SemiBold;
        var detailHeader = new StackPanel { Spacing = 2 };
        detailHeader.Children.Add(_detailTitle);
        detailHeader.Children.Add(_detailMetaHost);

        _nodeFilterBox.PlaceholderText = Loc.T("subs.filterPlaceholder");
        _nodeFilterBox.TextChanged += (_, _) => ApplyNodeFilter();
        _nodeFilterBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(_nodeFilterBox.Text))
            {
                _nodeFilterBox.Text = "";
                e.Handled = true;
            }
        };

        var importRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        importRow.Children.Add(Pad(UiKit.Key("subs.targetProfile", "fieldLabel")));
        importRow.Children.Add(Pad(_targetCombo));
        importRow.Children.Add(Pad(_addButton));
        importRow.Children.Add(Pad(_addGroupButton));
        importRow.Children.Add(Pad(UiKit.Button("subs.createProfile", () => CreateProfile(), "link")));
        importRow.Children.Add(Pad(_nodeFilterBox));

        _nodesTableHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,1.1*,1.6*,Auto"),
            Margin = new Thickness(12, 0, 12, 4),
        };
        AddHeader(_nodesTableHeader, 0, "subs.nodeName");
        AddHeader(_nodesTableHeader, 1, "subs.method");
        AddHeader(_nodesTableHeader, 2, "subs.server");
        AddHeader(_nodesTableHeader, 3, "ui.info");

        var yesText = Loc.T("ui.yes");
        var unsupportedText = Loc.T("subs.unsupported");
        _nodesList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ItemTemplate = new FuncDataTemplate<SubscriptionNode>((node, _) =>
            {
                if (node is null)
                    return new Border();
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,1.1*,1.6*,Auto") };
                var name = UiKit.Text(node.Name, null, size: 12, wrap: true);
                name.Margin = new Thickness(0, 2, 8, 2);
                Grid.SetColumn(name, 0);
                var method = UiKit.Text(node.Method, "mono", size: 11.5, wrap: true);
                method.Margin = new Thickness(0, 2, 8, 2);
                Grid.SetColumn(method, 1);
                var endpoint = UiKit.Text(node.Endpoint, "mono", size: 11.5, wrap: true);
                endpoint.Margin = new Thickness(0, 2, 8, 2);
                Grid.SetColumn(endpoint, 2);
                var badge = UiKit.Badge(
                    node.Supported ? yesText : unsupportedText,
                    node.Supported ? UiKit.SuccessSolidBrush : UiKit.DangerSolidBrush);
                badge.Margin = new Thickness(0, 2, 0, 2);
                Grid.SetColumn(badge, 3);
                grid.Children.Add(name);
                grid.Children.Add(method);
                grid.Children.Add(endpoint);
                grid.Children.Add(badge);

                if (node.Supported || node.Note.Length == 0)
                    return grid;

                var stack = new StackPanel { Spacing = 2 };
                stack.Children.Add(grid);
                stack.Children.Add(UiKit.Text(node.Note, "caption", wrap: true));
                return stack;
            }),
        };

        var nodesContainer = new Grid();
        nodesContainer.Children.Add(_nodesList);
        nodesContainer.Children.Add(_emptyNodes);

        var rightGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*") };
        var sep = UiKit.Separator();
        Grid.SetRow(detailHeader, 0);
        Grid.SetRow(importRow, 1);
        Grid.SetRow(sep, 2);
        Grid.SetRow(_nodesTableHeader, 3);
        Grid.SetRow(nodesContainer, 4);
        rightGrid.Children.Add(detailHeader);
        rightGrid.Children.Add(importRow);
        rightGrid.Children.Add(sep);
        rightGrid.Children.Add(_nodesTableHeader);
        rightGrid.Children.Add(nodesContainer);
        var right = UiKit.Card(rightGrid);
        right.Margin = new Thickness(0);

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(listCard, 0);
        Grid.SetColumn(right, 1);
        columns.Children.Add(listCard);
        columns.Children.Add(right);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        var header = UiKit.PageHeader("subs.title", "subs.subtitle");
        _status.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(header, 0);
        Grid.SetRow(_status, 1);
        Grid.SetRow(columns, 2);
        root.Children.Add(header);
        root.Children.Add(_status);
        root.Children.Add(columns);
        Content = root;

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

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _addSubButton.IsEnabled = !busy;
        _updateAllButton.IsEnabled = !busy;
    }

    private void OnChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                Rebuild();
        });

    private void OnProfilesChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                ReloadTargets();
        });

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
            _status.Foreground = UiKit.DangerSolidBrush;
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
            row.Children.Add(UiKit.Badge($"{sub.SupportedCount}/{sub.Nodes.Count}", sub.SupportedCount > 0 ? UiKit.SuccessSolidBrush : UiKit.WarningSolidBrush));
            title.Children.Add(row);
            title.Children.Add(UiKit.Caption(sub.LastUpdated is null
                ? Loc.T("subs.noNodes")
                : Loc.T("subs.lastUpdated") + " " + sub.LastUpdated.Value.ToString("yyyy-MM-dd HH:mm")));

            var card = new Border
            {
                Child = title,
                Cursor = UiKit.HandCursor,
            };
            card.Classes.Add("listItem");
            if (selected)
                card.Classes.Add("selected");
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
            actions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteAsync(selectedSub), "dangerLink")));
        }
        if (actions.Children.Count > 0)
            _listHost.Children.Add(actions);

        RebuildDetails(selectedSub);
    }

    private void RebuildDetails(SubscriptionInfo? sub)
    {
        _currentSub = sub;
        _addButton.IsEnabled = sub is not null && sub.Nodes.Any(n => n.Supported);
        _addGroupButton.IsEnabled = _addButton.IsEnabled;

        if (sub is null)
        {
            _detailTitle.Text = Loc.T("subs.title");
            _detailMetaHost.Children.Clear();
            _detailMeta.ClearValue(TextBlock.ForegroundProperty);
            _detailMeta.Text = Loc.T("subs.subtitle");
            _detailMetaHost.Children.Add(_detailMeta);
            _nodeFilterBox.IsVisible = false;
            _nodesTableHeader.IsVisible = false;
            _nodesList.ItemsSource = null;
            _nodesList.IsVisible = false;
            _emptyNodes.IsVisible = true;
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
            _detailMeta.Foreground = UiKit.DangerSolidBrush;
            _detailMetaHost.Children.Add(_detailMeta);
        }

        _nodeFilterBox.IsVisible = sub.Nodes.Count > 0;
        ApplyNodeFilter();
    }

    private void ApplyNodeFilter()
    {
        var nodes = _currentSub?.Nodes;
        if (nodes is null || nodes.Count == 0)
        {
            _nodesTableHeader.IsVisible = false;
            _nodesList.ItemsSource = null;
            _nodesList.IsVisible = false;
            _emptyNodes.IsVisible = true;
            return;
        }

        var query = (_nodeFilterBox.Text ?? "").Trim();
        IReadOnlyList<SubscriptionNode> visible;
        if (query.Length == 0)
        {
            visible = nodes;
        }
        else
        {
            var filtered = new List<SubscriptionNode>();
            foreach (var n in nodes)
            {
                if (n.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    n.Server.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    n.Method.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Add(n);
                }
            }
            visible = filtered;
        }

        _nodesTableHeader.IsVisible = visible.Count > 0;
        _nodesList.ItemsSource = visible;
        _nodesList.IsVisible = visible.Count > 0;
        _emptyNodes.IsVisible = visible.Count == 0;
    }

    private static void AddHeader(Grid grid, int column, string key)
    {
        var tb = UiKit.Text(key.Length == 0 ? "" : Loc.T(key), "caption");
        Grid.SetColumn(tb, column);
        grid.Children.Add(tb);
    }

    // -----------------------------------------------------------------------
    // Actions
    // -----------------------------------------------------------------------

    private async Task AddAsync()
    {
        var owner = Window;
        if (_busy || owner is null)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        var result = await Dialogs.SubscriptionAsync(owner, "dialog.addSubscription");
        if (_disposed || result is null)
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
            return;
        }
        _selectedId = info.Id;
        SetBusy(true);
        _status.Text = Loc.T("ui.loading");
        try
        {
            var (ok, message) = await SubscriptionService.UpdateAsync(info);
            if (!_disposed)
                _status.Text = ok ? message : Loc.F("rules.downloadFailed", message);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _status.Text = Loc.F("rules.downloadFailed", ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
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
        SetBusy(true);
        _selectedId = info.Id;
        _status.Text = Loc.F("subs.updating", info.Name);
        try
        {
            var (ok, message) = await SubscriptionService.UpdateAsync(info);
            if (!_disposed)
                _status.Text = ok ? message : Loc.F("rules.downloadFailed", message);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _status.Text = Loc.F("rules.downloadFailed", ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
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
        var subs = SubscriptionService.All();
        if (subs.Count == 0)
            return;

        SetBusy(true);
        var okCount = 0;
        var failCount = 0;
        try
        {
            using var gate = new SemaphoreSlim(4, 4);
            var tasks = new List<Task>(subs.Count);
            foreach (var info in subs)
            {
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        if (_disposed)
                            return;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!_disposed)
                                _status.Text = Loc.F("subs.updating", info.Name);
                        });
                        var (ok, _) = await SubscriptionService.UpdateAsync(info, deferSave: true);
                        if (ok) Interlocked.Increment(ref okCount);
                        else Interlocked.Increment(ref failCount);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }
            await Task.WhenAll(tasks);
            SubscriptionService.Save();

            if (!_disposed)
                _status.Text = Loc.F("rules.downloadAllDone", okCount, failCount);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _status.Text = Loc.F("rules.downloadFailed", ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task EditAsync(SubscriptionInfo info)
    {
        var owner = Window;
        if (_busy || owner is null)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        var result = await Dialogs.SubscriptionAsync(owner, "dialog.editSubscription", info.Name, info.Url);
        if (_disposed || result is null)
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
        }
    }

    private async Task DeleteAsync(SubscriptionInfo info)
    {
        var owner = Window;
        if (_busy || owner is null)
            return;
        if (SubscriptionService.IsReadOnly)
        {
            _status.Text = SubscriptionService.LoadError;
            return;
        }
        if (AppHost.Settings.ConfirmDestructiveActions)
        {
            if (!await Dialogs.ConfirmAsync(owner, Loc.T("ui.confirmDeleteTitle"), Loc.F("subs.deleteConfirm", info.Name)))
                return;
            if (_disposed)
                return;
        }
        if (!SubscriptionService.Delete(info))
        {
            _status.Text = SubscriptionService.SaveError;
            Rebuild();
            return;
        }
        _selectedId = null;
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
        // Do not switch the active profile out from under a running core.
        if (AppHost.CurrentProfileName is null && !AppHost.Core.IsRunning)
            AppHost.SelectProfile(created, force: true);
        _status.Text = Loc.F("subs.profileCreated", created);
    }

    public void Dispose()
    {
        _disposed = true;
        SubscriptionService.Changed -= OnChanged;
        AppHost.ProfilesChanged -= OnProfilesChanged;
        AppHost.ProfileChanged -= OnProfilesChanged;
    }
}
