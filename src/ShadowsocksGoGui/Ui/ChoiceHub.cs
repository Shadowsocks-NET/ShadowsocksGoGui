using System;
using System.Collections.Generic;
using System.Linq;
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
        {
            Schedule();
        }
        else
        {
            Dispatcher.UIThread.Post(Schedule);
        }
    }

    private static void Schedule()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _timer.Tick += (_, _) =>
            {
                _timer!.Stop();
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
            "clientsOnly" => cfg is null ? Array.Empty<string>() : cfg.Clients.Select(c => c.Name).Where(NotEmpty).ToList(),
            "clients" => cfg is null ? Array.Empty<string>() :
                cfg.Clients.Select(c => c.Name).Concat(cfg.ClientGroups.Select(g => g.Name)).Where(NotEmpty).ToList(),
            "outboundClients" => Outbound(cfg, includeReject: true),
            "servers" => cfg?.Servers.Select(s => s.Name).Where(NotEmpty).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>(),
            "resolvers" => cfg?.Dns.Select(d => d.Name).Where(NotEmpty).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>(),
            "declaredDomainSets" => cfg?.Router.DomainSets.Select(s => s.Name).Where(NotEmpty).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>(),
            "declaredPrefixSets" => cfg?.Router.PrefixSets.Select(s => s.Name).Where(NotEmpty).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>(),
            "libraryDomainSets" => RuleSetService.ForKind("domain").Select(s => s.Name).ToList(),
            "libraryPrefixSets" => RuleSetService.ForKind("prefix").Select(s => s.Name).ToList(),
            "certLists" => cfg?.Certs.CertLists.Select(c => c.Name).Where(NotEmpty).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>(),
            "caPools" => cfg?.Certs.X509CertPools.Select(c => c.Name).Where(NotEmpty).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>(),
            _ => Array.Empty<string>(),
        };
    }

    private static IReadOnlyList<string> Outbound(ConfigFile? cfg, bool includeReject)
    {
        var list = cfg is null
            ? new List<string>()
            : cfg.Clients.Select(c => c.Name).Concat(cfg.ClientGroups.Select(g => g.Name)).Where(NotEmpty).ToList();
        if (includeReject)
            list.Add("reject");
        return list;
    }

    private static bool NotEmpty(string s) => !string.IsNullOrWhiteSpace(s);

    /// <summary>Display text for a picker value. "reject" gets a friendly label.</summary>
    public static string Display(string value) =>
        value == "reject" ? Localization.Loc.T("choice.rejectValue") : value;

    public static string? ResolveLibraryPath(string kind, string name)
    {
        var info = RuleSetService.Find(kind, name);
        return info?.Path;
    }
}
