using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ShadowsocksGoGui.Models;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>
/// Supplies the values of "pick an already-defined object" combo boxes.
/// Sources are recomputed on demand from the active profile plus the global rule set library,
/// and <see cref="Changed"/> fires (debounced) whenever any of them may have changed.
/// </summary>
public static class ChoiceHub
{
    private static ConfigFile? _config;
    private static DispatcherTimer? _timer;
    private static bool _subscribed;

    public static event EventHandler? Changed;

    public static ConfigFile? Config => _config;

    public static void Attach(ConfigFile? config)
    {
        if (!_subscribed)
        {
            CfgObject.AnyChanged += OnAnyChanged;
            _subscribed = true;
        }
        _config = config;
        Notify();
    }

    private static void OnAnyChanged(object? sender, EventArgs e)
    {
        if (Changed is null || _config is null || sender is not object changed || !_config.Contains(changed))
            return;
        Notify();
    }

    public static void Notify()
    {
        if (Dispatcher.UIThread.CheckAccess())
            Schedule();
        else
            Dispatcher.UIThread.Post(Schedule);
    }

    private static void Schedule()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                Changed?.Invoke(null, EventArgs.Empty);
            };
        }
        _timer.Stop();
        _timer.Start();
    }

    public static IReadOnlyList<string> Get(string source) => Get(source, _config);

    public static IReadOnlyList<string> Get(string source, ConfigFile? cfg)
    {
        return source switch
        {
            "clientsOnly" => CollectNames(cfg?.Clients, static c => c.Name),
            "clients" => CollectClientsAndGroups(cfg, includeReject: false),
            "outboundClients" => CollectClientsAndGroups(cfg, includeReject: true),
            "servers" => CollectNames(cfg?.Servers, static s => s.Name),
            "resolvers" => CollectNames(cfg?.Dns, static d => d.Name),
            "declaredDomainSets" => CollectNames(cfg?.Router.DomainSets, static s => s.Name),
            "declaredPrefixSets" => CollectNames(cfg?.Router.PrefixSets, static s => s.Name),
            "libraryDomainSets" => CollectRuleSetNames("domain"),
            "libraryPrefixSets" => CollectRuleSetNames("prefix"),
            "certLists" => CollectNames(cfg?.Certs.CertLists, static c => c.Name),
            "caPools" => CollectNames(cfg?.Certs.X509CertPools, static c => c.Name),
            _ => [],
        };
    }

    private static IReadOnlyList<string> CollectNames<T>(IReadOnlyList<T>? items, Func<T, string> selector)
    {
        if (items is null || items.Count == 0)
            return [];
        var list = new List<string>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var name = selector(items[i]);
            if (!string.IsNullOrWhiteSpace(name))
                list.Add(name);
        }
        return list;
    }

    private static IReadOnlyList<string> CollectClientsAndGroups(ConfigFile? cfg, bool includeReject)
    {
        var capacity = (cfg?.Clients.Count ?? 0) + (cfg?.ClientGroups.Count ?? 0) + (includeReject ? 1 : 0);
        if (capacity == 0)
            return [];
        var list = new List<string>(capacity);
        if (cfg is not null)
        {
            foreach (var c in cfg.Clients)
                if (!string.IsNullOrWhiteSpace(c.Name))
                    list.Add(c.Name);
            foreach (var g in cfg.ClientGroups)
                if (!string.IsNullOrWhiteSpace(g.Name))
                    list.Add(g.Name);
        }
        if (includeReject)
            list.Add("reject");
        return list;
    }

    private static IReadOnlyList<string> CollectRuleSetNames(string kind)
    {
        var sets = RuleSetService.ForKind(kind);
        if (sets.Count == 0)
            return [];
        var list = new List<string>(sets.Count);
        for (var i = 0; i < sets.Count; i++)
            list.Add(sets[i].Name);
        return list;
    }

    /// <summary>Display text for a picker value. "reject" gets a friendly label.</summary>
    public static string Display(string value) =>
        value == "reject" ? Localization.Loc.T("choice.rejectValue") : value;

    public static string? ResolveLibraryPath(string kind, string name) =>
        RuleSetService.Find(kind, name)?.Path;
}
