using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui.Pages;

/// <summary>Global domain/prefix rule library with online updates and presets.</summary>
public sealed class RuleSetsPage : UserControl, IDisposable
{
    private readonly StackPanel _domainHost = new() { Spacing = 2 };
    private readonly StackPanel _prefixHost = new() { Spacing = 2 };
    private readonly TextBlock _status = UiKit.Text("", "caption", wrap: true);
    private bool _busy;
    private bool _disposed;

    public RuleSetsPage()
    {
        var domainCard = BuildColumn("rules.domains", "domain", _domainHost);
        var prefixCard = BuildColumn("rules.prefixes", "prefix", _prefixHost);

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(domainCard, 0);
        Grid.SetColumn(prefixCard, 1);
        domainCard.Margin = new Thickness(0, 0, 12, 12);
        columns.Children.Add(domainCard);
        columns.Children.Add(prefixCard);

        var catalog = BuildCatalog();

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(UiKit.PageHeader("rules.title", "rules.subtitle"));
        root.Children.Add(_status);
        root.Children.Add(columns);
        root.Children.Add(catalog);
        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };

        RuleSetService.Changed += OnLibraryChanged;
        Rebuild();
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    private void OnLibraryChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
                Rebuild();
        });

    private Control BuildColumn(string titleKey, string kind, StackPanel host)
    {
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(UiKit.Key(titleKey, "sectionTitle"));
        header.Children.Add(UiKit.Caption(Loc.T(kind == "domain" ? "rules.domainsHint" : "rules.prefixesHint")));

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 8) };
        actions.Children.Add(Pad(UiKit.Button("rules.newSet", () => _ = CreateSetAsync(kind), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("rules.importSet", () => _ = ImportAsync(kind), "ghost")));

        return UiKit.Card(UiKit.Stack(0, header, actions, host));
    }

    private static Control Pad(Control c)
    {
        c.Margin = new Thickness(0, 0, 8, 4);
        return c;
    }

    private void Rebuild()
    {
        RebuildHost(_domainHost, RuleSetService.ForKind("domain"));
        RebuildHost(_prefixHost, RuleSetService.ForKind("prefix"));
    }

    private void RebuildHost(StackPanel host, System.Collections.Generic.IReadOnlyList<RuleSetInfo> sets)
    {
        host.Children.Clear();
        if (sets.Count == 0)
        {
            host.Children.Add(UiKit.Empty("rules.noSets"));
            return;
        }
        foreach (var info in sets)
            host.Children.Add(BuildSetCard(info));
    }

    private Control BuildSetCard(RuleSetInfo info)
    {
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var name = UiKit.Text(info.Name, null, size: 13.5);
        name.FontWeight = FontWeight.SemiBold;
        titleRow.Children.Add(name);
        if (info.LastUpdated is null)
            titleRow.Children.Add(UiKit.Badge(Loc.T("rules.notDownloaded"), "#D97706"));
        else
            titleRow.Children.Add(UiKit.Badge(Loc.F("rules.entriesCount", info.Count), "#16A34A"));

        var meta = new StackPanel { Spacing = 1 };
        meta.Children.Add(titleRow);
        meta.Children.Add(UiKit.Caption(info.LastUpdated is null
            ? Loc.T("rules.notDownloaded")
            : Loc.F("rules.updatedAt", info.LastUpdated.Value.ToString("yyyy-MM-dd HH:mm"))));

        var path = UiKit.Text(info.Path, "caption", wrap: true);
        path.Cursor = UiKit.HandCursor;
        path.PointerPressed += (_, _) => AppHost.OpenInExplorer(Path.GetDirectoryName(info.Path) ?? AppPaths.RulesDir);
        meta.Children.Add(path);

        if (info.SourceUrl.Length > 0)
        {
            var src = UiKit.Text(
                Loc.T("ui.sourceUrl") + ": " + PrivacyText.SourceLabel(info.SourceUrl),
                "caption", wrap: true);
            meta.Children.Add(src);
        }
        if (info.LastError.Length > 0)
        {
            var err = UiKit.Text(info.LastError, "caption", wrap: true);
            err.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
            meta.Children.Add(err);
        }

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(Pad(UiKit.Button("ui.update", () => _ = UpdateAsync(info), "link")));
        actions.Children.Add(Pad(UiKit.Button("ui.edit", () => _ = EditAsync(info), "link")));
        actions.Children.Add(Pad(UiKit.Button("ui.preview", () => _ = PreviewAsync(info), "link")));
        actions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteAsync(info), "link")));
        meta.Children.Add(actions);

        var border = UiKit.Soft(meta, 10);
        border.Margin = new Thickness(0, 0, 0, 6);
        return border;
    }

    // -----------------------------------------------------------------------
    // Actions
    // -----------------------------------------------------------------------

    private async Task CreateSetAsync(string kind)
    {
        var owner = Window;
        if (owner is null)
            return;
        var result = await Dialogs.RuleSetAsync(owner, kind, "rules.newSet");
        if (_disposed || result is not { } created)
            return;
        try
        {
            var info = RuleSetService.CreateEmpty(kind, created.Name, created.Format);
            _status.Text = Loc.F("rules.downloadSuccess", info.Name, "0");
        }
        catch (Exception ex)
        {
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task ImportAsync(string kind)
    {
        if (_busy)
            return;
        var owner = Window;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("rules.importSet"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("ui.fileFilterText")) { Patterns = new[] { "*.txt", "*.*" } },
            },
        });
        if (_disposed || files.Count == 0)
            return;
        var path = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
        var name = Path.GetFileNameWithoutExtension(path);
        _busy = true;
        try
        {
            var (ok, message) = await RuleSetService.ImportAsync(kind, name, path, "auto");
            if (!_disposed)
                _status.Text = ok ? Loc.F("rules.downloadSuccess", name, message) : Loc.F("rules.downloadFailed", message);
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                _status.Text = Loc.F("rules.downloadFailed", ex.Message);
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task UpdateAsync(RuleSetInfo info)
    {
        if (_busy)
            return;
        if (string.IsNullOrWhiteSpace(info.SourceUrl))
        {
            await EditAsync(info);
            if (_disposed || string.IsNullOrWhiteSpace(info.SourceUrl))
                return;
        }
        _busy = true;
        try
        {
            _status.Text = Loc.F("rules.downloading", info.Name);
            var (ok, message) = await RuleSetService.DownloadAsync(info);
            if (!_disposed)
                _status.Text = ok
                    ? Loc.F("rules.downloadSuccess", info.Name, message)
                    : Loc.F("rules.downloadFailed", message);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _status.Text = Loc.F("rules.downloadFailed", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task EditAsync(RuleSetInfo info)
    {
        var owner = Window;
        if (owner is null)
            return;
        try
        {
            var result = await Dialogs.RuleSetSourceAsync(owner, info.Name, info.SourceUrl, info.Format, info.Kind);
            if (_disposed || result is null)
                return;
            info.SourceUrl = result.Value.Url;
            info.Format = result.Value.Format;
            RuleSetService.Save();
        }
        catch (Exception ex)
        {
            Diag.Exception("RuleSetsPage.Edit", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task PreviewAsync(RuleSetInfo info)
    {
        var owner = Window;
        if (owner is null)
            return;
        var text = RuleSetService.Preview(info, 60);
        await Dialogs.InfoAsync(owner, Loc.F("rules.previewTitle") + " · " + info.Name, text);
    }

    private async Task DeleteAsync(RuleSetInfo info)
    {
        var owner = Window;
        if (owner is null)
            return;
        try
        {
            if (AppHost.Settings.ConfirmDestructiveActions)
            {
                if (!await Dialogs.ConfirmAsync(owner, Loc.T("ui.confirmDeleteTitle"), Loc.F("rules.deleteConfirm", info.Name)))
                    return;
                if (_disposed)
                    return;
            }
            RuleSetService.Delete(info);
        }
        catch (Exception ex)
        {
            Diag.Exception("RuleSetsPage.Delete", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    // -----------------------------------------------------------------------
    // Catalog
    // -----------------------------------------------------------------------

    private Control BuildCatalog()
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var preset in RuleSetService.Catalog)
        {
            var title = UiKit.Text(Loc.IsChinese ? preset.TitleZh : preset.TitleEn, null, size: 13);
            title.FontWeight = FontWeight.SemiBold;
            var desc = UiKit.Caption(Loc.IsChinese ? preset.DescZh : preset.DescEn);
            var kind = UiKit.Badge(Loc.Kind(preset.Kind), preset.Kind == "domain" ? "#2563EB" : "#7C3AED");

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            header.Children.Add(title);
            header.Children.Add(kind);

            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(header);
            body.Children.Add(desc);
            body.Children.Add(UiKit.Text(preset.Url, "caption", wrap: true));

            var button = UiKit.Button("rules.addPreset", () => _ = DownloadPresetAsync(preset), "ghost");
            body.Children.Add(button);

            var card = new Border
            {
                Child = body,
                Width = 360,
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(UiKit.BorderColor),
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(UiKit.IsDark ? Color.Parse("#1E222A") : Color.Parse("#FBFCFD")),
            };
            wrap.Children.Add(card);
        }

        return UiKit.Card(UiKit.Stack(8,
            UiKit.Key("rules.catalog", "sectionTitle"),
            UiKit.Key("rules.catalogHint", "caption"),
            wrap));
    }

    private async Task DownloadPresetAsync(RulePreset preset)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            var existing = RuleSetService.Find(preset.Kind, preset.Name);
            RuleSetInfo info;
            if (existing is null)
            {
                info = RuleSetService.CreateEmpty(preset.Kind, preset.Name, preset.Format);
            }
            else
            {
                info = existing;
            }
            info.Format = preset.Format;
            info.SourceUrl = preset.Url;
            _status.Text = Loc.F("rules.downloading", info.Name);
            var (ok, message) = await RuleSetService.DownloadAsync(info);
            if (!_disposed)
                _status.Text = ok
                    ? Loc.F("rules.downloadSuccess", info.Name, message)
                    : Loc.F("rules.downloadFailed", message);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _status.Text = Loc.F("rules.downloadFailed", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        RuleSetService.Changed -= OnLibraryChanged;
    }
}
