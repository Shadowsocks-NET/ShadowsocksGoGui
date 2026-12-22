using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ShadowsocksGoGui.Localization;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui.Pages;

/// <summary>Global domain/prefix rule library, GeoIP MMDB manager, and recommended routing setup.</summary>
public sealed class RuleSetsPage : UserControl, IDisposable
{
    private readonly StackPanel _geoIpHost = new() { Spacing = 8 };
    private readonly StackPanel _domainHost = new() { Spacing = 2 };
    private readonly StackPanel _prefixHost = new() { Spacing = 2 };
    private readonly StackPanel _catalogHost = new() { Spacing = 12 };
    private readonly TextBlock _status = UiKit.Text("", "caption", wrap: true);
    private Button? _downloadPackButton;
    private Button? _updateAllButton;
    private string _selectedGeoIpVariant = "country";
    private bool _busy;
    private bool _disposed;

    public RuleSetsPage()
    {
        _selectedGeoIpVariant = RuleSetService.GetGeoIp().Variant;
        if (!RuleSetService.GeoIpPresets.Any(p => string.Equals(p.Id, _selectedGeoIpVariant, StringComparison.OrdinalIgnoreCase)))
            _selectedGeoIpVariant = RuleSetService.GeoIpPresets[0].Id;

        _status.IsVisible = false;
        _status.Margin = new Thickness(0, 4, 0, 0);

        var frameworkCard = BuildFrameworkCard();
        var geoIpCard = UiKit.Card(UiKit.Stack(6,
            UiKit.SectionHeader("rules.geoIpTitle", "rules.geoIpHint"),
            _geoIpHost));

        var domainCard = BuildColumn("rules.domains", "domain", _domainHost);
        var prefixCard = BuildColumn("rules.prefixes", "prefix", _prefixHost);

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(domainCard, 0);
        Grid.SetColumn(prefixCard, 1);
        domainCard.Margin = new Thickness(0, 0, 12, 12);
        columns.Children.Add(domainCard);
        columns.Children.Add(prefixCard);

        var catalogCard = UiKit.Card(UiKit.Stack(8,
            UiKit.Key("rules.catalog", "sectionTitle"),
            UiKit.Key("rules.catalogHint", "caption"),
            _catalogHost));

        var root = new StackPanel { Spacing = 0 };
        root.Children.Add(UiKit.PageHeader("rules.title", "rules.subtitle"));
        root.Children.Add(frameworkCard);
        root.Children.Add(geoIpCard);
        root.Children.Add(columns);
        root.Children.Add(catalogCard);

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

    private void SetStatus(string text, bool isError = false)
    {
        _status.Text = text;
        _status.IsVisible = text.Length > 0;
        _status.Foreground = isError ? UiKit.DangerBrush : UiKit.SecondaryBrush;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (_downloadPackButton is not null) _downloadPackButton.IsEnabled = !busy;
        if (_updateAllButton is not null) _updateAllButton.IsEnabled = !busy;
    }

    private Control BuildFrameworkCard()
    {
        _downloadPackButton = UiKit.Button("rules.downloadPack", () => _ = DownloadRecommendedPackAsync(), "primary");
        _updateAllButton = UiKit.Button("rules.downloadAll", () => _ = UpdateAllAsync(), "ghost");
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(Pad(_downloadPackButton));
        actions.Children.Add(Pad(UiKit.Button("rules.applyFramework", () => _ = ApplyFrameworkAsync(), "ghost")));
        actions.Children.Add(Pad(_updateAllButton));

        return UiKit.Card(UiKit.Stack(6,
            UiKit.SectionHeader("rules.frameworkTitle", "rules.frameworkDesc"),
            actions,
            _status));
    }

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
        RebuildGeoIp();
        RebuildHost(_domainHost, RuleSetService.ForKind("domain"));
        RebuildHost(_prefixHost, RuleSetService.ForKind("prefix"));
        RebuildCatalog();
    }

    private void RebuildGeoIp()
    {
        _geoIpHost.Children.Clear();
        var geo = RuleSetService.GetGeoIp();

        var variantCombo = new ComboBox { Classes = { "field" }, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left };
        var items = RuleSetService.GeoIpPresets.Select(p => new ComboBoxItem
        {
            Content = Loc.IsChinese ? p.TitleZh : p.TitleEn,
            Tag = p.Id,
        }).ToList();
        variantCombo.ItemsSource = items;
        var selected = items.FirstOrDefault(i => string.Equals((string?)i.Tag, _selectedGeoIpVariant, StringComparison.OrdinalIgnoreCase)) ?? items[0];
        variantCombo.SelectedItem = selected;
        var selectedPreset = RuleSetService.GeoIpPresets.First(p => string.Equals(p.Id, (string?)selected.Tag, StringComparison.OrdinalIgnoreCase));
        var variantDesc = UiKit.Caption(Loc.IsChinese ? selectedPreset.DescZh : selectedPreset.DescEn);

        variantCombo.SelectionChanged += (_, _) =>
        {
            if (variantCombo.SelectedItem is ComboBoxItem item && item.Tag is string id)
            {
                _selectedGeoIpVariant = id;
                var preset = RuleSetService.GeoIpPresets.FirstOrDefault(p => p.Id == id);
                if (preset is not null)
                    variantDesc.Text = Loc.IsChinese ? preset.DescZh : preset.DescEn;
            }
        };

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var title = UiKit.Text("Country.mmdb", null, size: 13.5);
        title.FontWeight = FontWeight.SemiBold;
        statusRow.Children.Add(title);
        if (geo.Exists)
            statusRow.Children.Add(UiKit.Badge(AtomicFile.FormatByteLimit(geo.SizeBytes), "#16A34A"));
        else
            statusRow.Children.Add(UiKit.Badge(Loc.T("rules.notDownloaded"), "#D97706"));

        var meta = new StackPanel { Spacing = 3 };
        meta.Children.Add(statusRow);
        meta.Children.Add(UiKit.Caption(geo.Exists && geo.LastUpdated is { } dt
            ? Loc.F("rules.updatedAt", dt.ToString("yyyy-MM-dd HH:mm"))
            : Loc.T("rules.notDownloaded")));

        var path = UiKit.Text(geo.Path, "caption", wrap: true);
        path.Cursor = UiKit.HandCursor;
        path.PointerPressed += (_, _) => AppHost.OpenInExplorer(Path.GetDirectoryName(geo.Path) ?? AppPaths.GeoIpDir);
        meta.Children.Add(path);

        if (geo.SourceUrl.Length > 0)
            meta.Children.Add(UiKit.Text(Loc.T("ui.sourceUrl") + ": " + PrivacyText.SourceLabel(geo.SourceUrl), "caption", wrap: true));

        if (geo.LastError.Length > 0)
        {
            var err = UiKit.Text(geo.LastError, "caption", wrap: true);
            err.Foreground = UiKit.DangerBrush;
            meta.Children.Add(err);
        }

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(Pad(UiKit.Button(geo.Exists ? "ui.update" : "ui.download", () => _ = DownloadGeoIpAsync(), "ghost")));
        actions.Children.Add(Pad(UiKit.Button("rules.geoIpImport", () => _ = ImportGeoIpAsync(), "ghost")));
        if (geo.Exists)
        {
            actions.Children.Add(Pad(UiKit.Button("rules.geoIpApply", () => ApplyGeoIpToProfile(), "link")));
            actions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteGeoIpAsync(), "dangerLink")));
        }

        _geoIpHost.Children.Add(variantCombo);
        _geoIpHost.Children.Add(variantDesc);
        _geoIpHost.Children.Add(UiKit.Soft(UiKit.Stack(4, meta, actions), 10));
    }

    private void RebuildHost(StackPanel host, IReadOnlyList<RuleSetInfo> sets)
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

        if (info.Kind == "domain")
            titleRow.Children.Add(UiKit.Badge(info.IsGob ? "gob" : "text", info.IsGob ? "#2563EB" : "#6B7280"));

        var exists = File.Exists(info.Path);
        if (!exists || info.LastUpdated is null)
            titleRow.Children.Add(UiKit.Badge(Loc.T("rules.notDownloaded"), "#D97706"));
        else if (info.IsGob)
            titleRow.Children.Add(UiKit.Badge(AtomicFile.FormatByteLimit(info.SizeBytes > 0 ? info.SizeBytes : new FileInfo(info.Path).Length), "#16A34A"));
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
            err.Foreground = UiKit.DangerBrush;
            meta.Children.Add(err);
        }

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(Pad(UiKit.Button("ui.update", () => _ = UpdateAsync(info), "link")));
        actions.Children.Add(Pad(UiKit.Button("ui.edit", () => _ = EditAsync(info), "link")));
        actions.Children.Add(Pad(UiKit.Button("ui.preview", () => _ = PreviewAsync(info), "link")));
        actions.Children.Add(Pad(UiKit.Button("ui.delete", () => _ = DeleteAsync(info), "dangerLink")));
        meta.Children.Add(actions);

        var border = UiKit.Soft(meta, 10);
        border.Margin = new Thickness(0, 0, 0, 6);
        return border;
    }

    // -----------------------------------------------------------------------
    // Catalog
    // -----------------------------------------------------------------------

    private void RebuildCatalog()
    {
        _catalogHost.Children.Clear();
        var installed = RuleSetService.All();

        AddCatalogSection("rules.catalogSsgoGob", RuleSetService.Catalog.Where(p => p.Group == "ssgo-gob"), installed, collapsed: false);
        AddCatalogSection("rules.catalogPrefix", RuleSetService.Catalog.Where(p => p.Group == "prefix"), installed, collapsed: false);
        AddCatalogSection("rules.catalogV2ray", RuleSetService.Catalog.Where(p => p.Group == "v2ray-text"), installed, collapsed: true);
    }

    private void AddCatalogSection(string titleKey, IEnumerable<RulePreset> presets, IReadOnlyList<RuleSetInfo> installed, bool collapsed)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var preset in presets)
        {
            var existing = installed.FirstOrDefault(s =>
                string.Equals(s.Kind, preset.Kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(s.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
            var isInstalled = existing is not null && File.Exists(existing.Path);

            var title = UiKit.Text(Loc.IsChinese ? preset.TitleZh : preset.TitleEn, null, size: 13);
            title.FontWeight = FontWeight.SemiBold;
            title.TextWrapping = TextWrapping.Wrap;
            var desc = UiKit.Caption(Loc.IsChinese ? preset.DescZh : preset.DescEn);

            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            badges.Children.Add(UiKit.Badge(
                preset.Kind == "domain" ? preset.Format : Loc.Kind(preset.Kind),
                preset.Kind == "domain" ? "#2563EB" : "#7C3AED"));
            if (preset.Recommended)
                badges.Children.Add(UiKit.Badge(Loc.T("rules.recommendedBadge"), "#D97706"));
            if (isInstalled)
                badges.Children.Add(UiKit.Badge(Loc.T("rules.presetUsed"), "#16A34A"));

            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(title);
            body.Children.Add(badges);
            body.Children.Add(desc);
            body.Children.Add(UiKit.Text(PrivacyText.SourceLabel(preset.Url), "caption", wrap: true));

            var button = UiKit.Button(isInstalled ? "rules.redownload" : "rules.addPreset", () => _ = DownloadPresetAsync(preset), "ghost");
            button.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(button);

            var card = new Border
            {
                Child = body,
                Width = 340,
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(10),
                BorderBrush = isInstalled ? UiKit.InstalledBorderBrush : UiKit.BorderBrush,
                BorderThickness = new Thickness(1),
                Background = UiKit.ItemBgBrush,
            };
            wrap.Children.Add(card);
        }

        if (collapsed)
        {
            var expander = new Expander
            {
                Header = UiKit.Text(Loc.T(titleKey), "fieldLabel"),
                Content = new Border { Padding = new Thickness(0, 8, 0, 0), Child = wrap },
                IsExpanded = false,
            };
            _catalogHost.Children.Add(expander);
        }
        else
        {
            var groupTitle = UiKit.Text(Loc.T(titleKey), "fieldLabel");
            groupTitle.FontSize = 14;
            groupTitle.FontWeight = FontWeight.SemiBold;
            _catalogHost.Children.Add(UiKit.Stack(6, groupTitle, wrap));
        }
    }

    // -----------------------------------------------------------------------
    // Actions
    // -----------------------------------------------------------------------

    private async Task DownloadRecommendedPackAsync()
    {
        if (_busy)
            return;
        SetBusy(true);
        try
        {
            var presets = RuleSetService.Catalog.Where(p => p.Recommended).ToList();
            var total = presets.Count + 1; // + Country.mmdb
            var succeeded = 0;
            var failed = 0;
            var completed = 0;

            using var gate = new SemaphoreSlim(4, 4);
            var tasks = new List<Task>(total);

            foreach (var preset in presets)
            {
                var info = PreparePresetInfo(preset);
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var (ok, _) = await RuleSetService.DownloadAsync(info, deferSave: true);
                        if (ok) Interlocked.Increment(ref succeeded);
                        else Interlocked.Increment(ref failed);
                        var done = Interlocked.Increment(ref completed);
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!_disposed)
                                SetStatus(Loc.F("rules.packProgress", done, total, preset.Name));
                        });
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }

            var variant = _selectedGeoIpVariant;
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    var (geoOk, _) = await RuleSetService.DownloadGeoIpAsync(variant, deferSave: true);
                    if (geoOk) Interlocked.Increment(ref succeeded);
                    else Interlocked.Increment(ref failed);
                    var done = Interlocked.Increment(ref completed);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed)
                            SetStatus(Loc.F("rules.packProgress", done, total, "Country.mmdb"));
                    });
                }
                finally
                {
                    gate.Release();
                }
            }));

            SetStatus(Loc.F("rules.packProgress", 0, total, presets.Count > 0 ? presets[0].Name : "Country.mmdb"));
            await Task.WhenAll(tasks);
            RuleSetService.Save();

            if (!_disposed)
                SetStatus(Loc.F("rules.packDone", succeeded, failed), isError: failed > 0);
        }
        catch (Exception ex)
        {
            Diag.Exception("RuleSetsPage.DownloadRecommendedPack", ex);
            if (!_disposed)
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ApplyFrameworkAsync()
    {
        var owner = Window;
        if (owner is null)
            return;
        var profileName = AppHost.CurrentProfileName;
        var cfg = AppHost.CurrentConfig;
        if (profileName is null || cfg is null)
        {
            await Dialogs.InfoAsync(owner, Loc.T("rules.frameworkTitle"), Loc.T("rules.applyFrameworkNoProfile"));
            return;
        }

        var hasAnyRule = RuleSetService.GetGeoIp().Exists ||
                         RuleSetService.Catalog.Where(p => p.Recommended)
                             .Any(p => RuleSetService.Find(p.Kind, p.Name) is { } s && File.Exists(s.Path));
        if (!hasAnyRule)
        {
            await Dialogs.InfoAsync(owner, Loc.T("rules.frameworkTitle"), Loc.T("rules.applyFrameworkNoRules"));
            return;
        }

        if (!await Dialogs.ConfirmAsync(owner, Loc.T("rules.frameworkTitle"),
                Loc.F("rules.applyFrameworkConfirm", profileName), "ui.apply"))
        {
            return;
        }
        if (_disposed || AppHost.CurrentProfileName != profileName || AppHost.CurrentConfig is null)
            return;

        try
        {
            var result = RuleSetService.ApplyRecommendedRouting(AppHost.CurrentConfig);
            AppHost.SaveCurrent();
            if (AppHost.Core.IsRunning)
                AppHost.SyncRunningConfigModified(profileName, AppHost.CurrentConfig);
            AppHost.NotifyProfilesChanged();
            ChoiceHub.Notify();
            SetStatus(Loc.F("rules.applyFrameworkDone",
                profileName, result.DomainSetsApplied, result.PrefixSetsApplied, result.RoutesAdded));
        }
        catch (Exception ex)
        {
            Diag.Exception("RuleSetsPage.ApplyFramework", ex);
            if (!_disposed)
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
        }
    }

    private async Task UpdateAllAsync()
    {
        if (_busy)
            return;
        SetBusy(true);
        try
        {
            var sets = RuleSetService.All().Where(s => !string.IsNullOrWhiteSpace(s.SourceUrl)).ToList();
            var geo = RuleSetService.GetGeoIp();
            var includeGeo = geo.Exists && !string.IsNullOrWhiteSpace(geo.SourceUrl);
            var total = sets.Count + (includeGeo ? 1 : 0);
            if (total == 0)
            {
                SetStatus(Loc.F("rules.downloadAllDone", 0, 0));
                return;
            }

            var succeeded = 0;
            var failed = 0;
            using var gate = new SemaphoreSlim(4, 4);
            var tasks = new List<Task>(total);

            foreach (var info in sets)
            {
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!_disposed)
                                SetStatus(Loc.F("rules.downloading", info.Name));
                        });
                        var (ok, _) = await RuleSetService.DownloadAsync(info, deferSave: true);
                        if (ok) Interlocked.Increment(ref succeeded);
                        else Interlocked.Increment(ref failed);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }

            if (includeGeo)
            {
                var customUrl = geo.Variant == "custom" ? geo.SourceUrl : null;
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!_disposed)
                                SetStatus(Loc.F("rules.downloading", "Country.mmdb"));
                        });
                        var (ok, _) = await RuleSetService.DownloadGeoIpAsync(geo.Variant, customUrl, deferSave: true);
                        if (ok) Interlocked.Increment(ref succeeded);
                        else Interlocked.Increment(ref failed);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }

            await Task.WhenAll(tasks);
            RuleSetService.Save();

            if (!_disposed)
                SetStatus(Loc.F("rules.downloadAllDone", succeeded, failed), isError: failed > 0);
        }
        catch (Exception ex)
        {
            Diag.Exception("RuleSetsPage.UpdateAll", ex);
            if (!_disposed)
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task DownloadGeoIpAsync()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            SetStatus(Loc.F("rules.downloading", "Country.mmdb"));
            var progress = new Progress<string>(msg =>
            {
                if (!_disposed)
                    SetStatus(msg);
            });
            var (ok, message) = await RuleSetService.DownloadGeoIpAsync(_selectedGeoIpVariant, progress: progress);
            if (!_disposed)
                SetStatus(ok
                    ? Loc.F("rules.downloadSuccess", "Country.mmdb", message)
                    : Loc.F("rules.downloadFailed", message), isError: !ok);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ImportGeoIpAsync()
    {
        if (_busy)
            return;
        var owner = Window;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("rules.geoIpImport"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("rules.geoIpFileFilter")) { Patterns = ["*.mmdb"] },
                new FilePickerFileType(Loc.T("rules.fileFilterAll")) { Patterns = ["*.*"] },
            ],
        });
        if (_disposed || files.Count == 0)
            return;
        var path = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
        _busy = true;
        try
        {
            var (ok, message) = await RuleSetService.ImportGeoIpAsync(path);
            if (!_disposed)
                SetStatus(ok
                    ? Loc.F("rules.downloadSuccess", "Country.mmdb", message)
                    : Loc.F("rules.downloadFailed", message), isError: !ok);
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
                await Dialogs.InfoAsync(owner, Loc.T("ui.error"), ex.Message);
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private void ApplyGeoIpToProfile()
    {
        var profileName = AppHost.CurrentProfileName;
        var cfg = AppHost.CurrentConfig;
        var geo = RuleSetService.GetGeoIp();
        if (profileName is null || cfg is null)
        {
            SetStatus(Loc.T("rules.applyFrameworkNoProfile"), isError: true);
            return;
        }
        if (!geo.Exists)
            return;
        cfg.Router.GeoLite2CountryDbPath = geo.Path;
        AppHost.SaveCurrent();
        if (AppHost.Core.IsRunning)
            AppHost.SyncRunningConfigModified(profileName, cfg);
        AppHost.NotifyProfilesChanged();
        SetStatus(Loc.F("rules.geoIpApplied", profileName, geo.Path));
    }

    private async Task DeleteGeoIpAsync()
    {
        var owner = Window;
        if (owner is null)
            return;
        if (AppHost.Settings.ConfirmDestructiveActions)
        {
            if (!await Dialogs.ConfirmAsync(owner, Loc.T("ui.confirmDeleteTitle"), Loc.T("rules.geoIpDeleteConfirm")))
                return;
            if (_disposed)
                return;
        }
        RuleSetService.DeleteGeoIp();
        SetStatus(Loc.T("ui.deleted"));
    }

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
            SetStatus(Loc.F("rules.downloadSuccess", info.Name, info.IsGob ? "gob" : "0"));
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
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("rules.importFilter")) { Patterns = ["*.txt", "*"] },
                new FilePickerFileType(Loc.T("rules.fileFilterAll")) { Patterns = ["*.*"] },
            ],
        });
        if (_disposed || files.Count == 0)
            return;
        _busy = true;
        try
        {
            var imported = 0;
            var failed = 0;
            var lastMessage = "";
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath() ?? file.Path.ToString();
                var fileName = Path.GetFileName(path);
                var (ok, message) = await RuleSetService.ImportAsync(kind, fileName, path, "auto");
                if (ok) imported++;
                else failed++;
                lastMessage = message;
            }
            if (!_disposed)
            {
                if (files.Count == 1)
                    SetStatus(failed == 0
                        ? Loc.F("rules.downloadSuccess", RuleSetService.InferNameFromFileName(files[0].Name, kind), lastMessage)
                        : Loc.F("rules.downloadFailed", lastMessage), isError: failed > 0);
                else
                    SetStatus(Loc.F("rules.importDone", imported, failed), isError: failed > 0);
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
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
            SetStatus(Loc.F("rules.downloading", info.Name));
            var progress = new Progress<string>(msg =>
            {
                if (!_disposed)
                    SetStatus(msg);
            });
            var (ok, message) = await RuleSetService.DownloadAsync(info, progress);
            if (!_disposed)
                SetStatus(ok
                    ? Loc.F("rules.downloadSuccess", info.Name, message)
                    : Loc.F("rules.downloadFailed", message), isError: !ok);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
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
        await Dialogs.InfoAsync(owner, Loc.T("rules.previewTitle") + " · " + info.Name, text);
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

    private async Task DownloadPresetAsync(RulePreset preset)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            SetStatus(Loc.F("rules.downloading", preset.Name));
            var (ok, message) = await DownloadPresetCoreAsync(preset);
            if (!_disposed)
                SetStatus(ok
                    ? Loc.F("rules.downloadSuccess", preset.Name, message)
                    : Loc.F("rules.downloadFailed", message), isError: !ok);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                SetStatus(Loc.F("rules.downloadFailed", ex.Message), isError: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private static RuleSetInfo PreparePresetInfo(RulePreset preset)
    {
        var existing = RuleSetService.Find(preset.Kind, preset.Name);
        var info = existing ?? RuleSetService.CreateEmpty(preset.Kind, preset.Name, preset.Format);
        info.Format = preset.Format;
        info.SourceUrl = preset.Url;
        return info;
    }

    private async Task<(bool Ok, string Message)> DownloadPresetCoreAsync(RulePreset preset)
    {
        var info = PreparePresetInfo(preset);
        var progress = new Progress<string>(msg =>
        {
            if (!_disposed)
                SetStatus(msg);
        });
        return await RuleSetService.DownloadAsync(info, progress);
    }

    public void Dispose()
    {
        _disposed = true;
        RuleSetService.Changed -= OnLibraryChanged;
    }
}
