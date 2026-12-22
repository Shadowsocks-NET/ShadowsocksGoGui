using System;
using System.Collections;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;

namespace ShadowsocksGoGui.Models;

internal enum CfgValueKind
{
    String,
    Bool,
    Int32,
    UInt64,
    StringList,
    IntList,
    NestedObject,
    ObjectList,
}

/// <summary>
/// Single-source-of-truth typed field descriptor for every <see cref="CfgObject"/> property.
/// Eliminates all runtime reflection from JSON serialization, object-tree containment checks,
/// null-element sanitization, and <c>FormBuilder</c> binding while remaining 100% trim-safe.
/// </summary>
internal abstract class CfgField
{
    public string ClrName { get; }
    public string JsonName { get; }
    public JsonEncodedText EncodedName { get; }
    public CfgValueKind ValueKind { get; }
    public bool Required { get; }

    protected CfgField(string clrName, string jsonName, CfgValueKind valueKind, bool required)
    {
        ClrName = clrName;
        JsonName = jsonName;
        EncodedName = JsonEncodedText.Encode(jsonName);
        ValueKind = valueKind;
        Required = required;
    }

    public abstract bool IsZero(CfgObject obj);
    public abstract void WriteJson(Utf8JsonWriter writer, CfgObject obj);
    public virtual void StripNulls(CfgObject obj) { }
    public virtual bool Contains(CfgObject obj, object target) => false;

    public virtual string GetString(CfgObject obj) => throw new InvalidOperationException($"{ClrName} is not a string field.");
    public virtual void SetString(CfgObject obj, string value) => throw new InvalidOperationException($"{ClrName} is not a string field.");
    public virtual bool GetBool(CfgObject obj) => throw new InvalidOperationException($"{ClrName} is not a bool field.");
    public virtual void SetBool(CfgObject obj, bool value) => throw new InvalidOperationException($"{ClrName} is not a bool field.");
    public virtual int GetInt(CfgObject obj) => throw new InvalidOperationException($"{ClrName} is not an int field.");
    public virtual void SetInt(CfgObject obj, int value) => throw new InvalidOperationException($"{ClrName} is not an int field.");
    public virtual ulong GetULong(CfgObject obj) => throw new InvalidOperationException($"{ClrName} is not a ulong field.");
    public virtual void SetULong(CfgObject obj, ulong value) => throw new InvalidOperationException($"{ClrName} is not a ulong field.");
    public virtual CfgObject? GetObject(CfgObject obj) => null;
    public virtual IList? GetList(CfgObject obj) => null;
}

internal sealed class CfgTypeMeta
{
    public CfgField[] Fields { get; }
    public CfgField[] ChildFields { get; }
    private readonly FrozenDictionary<string, CfgField> _byClrName;

    public CfgTypeMeta(CfgField[] fields)
    {
        Fields = fields;
        var children = new List<CfgField>();
        var map = new Dictionary<string, CfgField>(fields.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            map[field.ClrName] = field;
            if (field.ValueKind is CfgValueKind.NestedObject or CfgValueKind.ObjectList or CfgValueKind.StringList or CfgValueKind.IntList)
                children.Add(field);
        }
        ChildFields = [.. children];
        _byClrName = map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public CfgField? FindField(string clrName) =>
        _byClrName.TryGetValue(clrName, out var field) ? field : null;
}

internal static class CfgMetadata
{
    private static readonly FrozenDictionary<Type, CfgTypeMeta> Registry = BuildRegistry();

    public static CfgTypeMeta Get(Type type) => Registry[type];

    public static CfgTypeMeta? TryGet(Type type) =>
        Registry.TryGetValue(type, out var meta) ? meta : null;

    public static CfgField? FindField(CfgObject model, string propName) =>
        Registry.TryGetValue(model.GetType(), out var meta) ? meta.FindField(propName) : null;

    /// <summary>
    /// TcpClientSelection/UdpClientSelection default Policy to "round-robin" for UI convenience;
    /// treat them as empty (omitzero) when no clients, probe settings, or unknown fields are set.
    /// </summary>
    public static bool IsEffectivelyZeroSelection(CfgObject obj) => obj switch
    {
        TcpClientSelection tcp => tcp.Clients.Count == 0 && tcp.Extra is not { Count: > 0 } && IsZeroObject(tcp.Probe),
        UdpClientSelection udp => udp.Clients.Count == 0 && udp.Extra is not { Count: > 0 } && IsZeroObject(udp.Probe),
        _ => false,
    };

    public static bool IsZeroObject(CfgObject? obj)
    {
        if (obj is null)
            return true;
        if (obj.Extra is { Count: > 0 })
            return false;
        if (IsEffectivelyZeroSelection(obj))
            return true;

        var meta = Registry[obj.GetType()];
        foreach (var field in meta.Fields)
        {
            if (!field.IsZero(obj))
                return false;
        }
        return true;
    }

    public static void WriteObject(Utf8JsonWriter writer, CfgObject obj)
    {
        writer.WriteStartObject();
        var meta = Registry[obj.GetType()];
        foreach (var field in meta.Fields)
        {
            if (!field.Required && field.IsZero(obj))
                continue;
            writer.WritePropertyName(field.EncodedName);
            field.WriteJson(writer, obj);
        }
        if (obj.Extra is { Count: > 0 })
        {
            foreach (var (key, elem) in obj.Extra)
            {
                writer.WritePropertyName(key);
                elem.WriteTo(writer);
            }
        }
        writer.WriteEndObject();
    }

    public static void StripNullListItems(CfgObject? obj)
    {
        if (obj is null || !Registry.TryGetValue(obj.GetType(), out var meta))
            return;
        foreach (var field in meta.ChildFields)
            field.StripNulls(obj);
    }

    public static bool ContainsObject(CfgObject root, object? target)
    {
        if (target is null)
            return false;
        if (ReferenceEquals(root, target))
            return true;
        if (target is string or JsonElement || target.GetType().IsValueType)
            return false;
        return ContainsCore(root, target);
    }

    private static bool ContainsCore(CfgObject node, object target)
    {
        if (ReferenceEquals(node, target))
            return true;
        if (!Registry.TryGetValue(node.GetType(), out var meta))
            return false;
        foreach (var field in meta.ChildFields)
        {
            if (field.Contains(node, target))
                return true;
        }
        return false;
    }

    // -----------------------------------------------------------------------
    // Concrete typed field implementations (zero reflection, zero boxing)
    // -----------------------------------------------------------------------

    private sealed class StringField<T>(string clr, string json, Func<T, string> get, Action<T, string> set, bool req = false, bool intOrString = false)
        : CfgField(clr, json, CfgValueKind.String, req) where T : CfgObject
    {
        public override bool IsZero(CfgObject obj) => get((T)obj).Length == 0;
        public override string GetString(CfgObject obj) => get((T)obj);
        public override void SetString(CfgObject obj, string value) => set((T)obj, value);

        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj)
        {
            var value = get((T)obj);
            if (intOrString && value.Length > 0 && IsAsciiDigits(value) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var num))
            {
                writer.WriteNumberValue(num);
                return;
            }
            writer.WriteStringValue(value);
        }

        private static bool IsAsciiDigits(string text)
        {
            foreach (var c in text)
            {
                if (!char.IsAsciiDigit(c))
                    return false;
            }
            return true;
        }
    }

    private sealed class BoolField<T>(string clr, string json, Func<T, bool> get, Action<T, bool> set, bool req = false)
        : CfgField(clr, json, CfgValueKind.Bool, req) where T : CfgObject
    {
        public override bool IsZero(CfgObject obj) => !get((T)obj);
        public override bool GetBool(CfgObject obj) => get((T)obj);
        public override void SetBool(CfgObject obj, bool value) => set((T)obj, value);
        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj) => writer.WriteBooleanValue(get((T)obj));
    }

    private sealed class IntField<T>(string clr, string json, Func<T, int> get, Action<T, int> set, bool req = false)
        : CfgField(clr, json, CfgValueKind.Int32, req) where T : CfgObject
    {
        public override bool IsZero(CfgObject obj) => get((T)obj) == 0;
        public override int GetInt(CfgObject obj) => get((T)obj);
        public override void SetInt(CfgObject obj, int value) => set((T)obj, value);
        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj) => writer.WriteNumberValue(get((T)obj));
    }

    private sealed class ULongField<T>(string clr, string json, Func<T, ulong> get, Action<T, ulong> set, bool req = false)
        : CfgField(clr, json, CfgValueKind.UInt64, req) where T : CfgObject
    {
        public override bool IsZero(CfgObject obj) => get((T)obj) == 0;
        public override ulong GetULong(CfgObject obj) => get((T)obj);
        public override void SetULong(CfgObject obj, ulong value) => set((T)obj, value);
        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj) => writer.WriteNumberValue(get((T)obj));
    }

    private sealed class StringListField<T>(string clr, string json, Func<T, ObservableCollection<string>> get, bool req = false)
        : CfgField(clr, json, CfgValueKind.StringList, req) where T : CfgObject
    {
        public override bool IsZero(CfgObject obj) => get((T)obj).Count == 0;
        public override IList GetList(CfgObject obj) => get((T)obj);

        public override void StripNulls(CfgObject obj)
        {
            var list = get((T)obj);
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] is null)
                    list.RemoveAt(i);
            }
        }

        public override bool Contains(CfgObject obj, object target) => ReferenceEquals(get((T)obj), target);

        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj)
        {
            writer.WriteStartArray();
            foreach (var item in get((T)obj))
                writer.WriteStringValue(item);
            writer.WriteEndArray();
        }
    }

    private sealed class IntListField<T>(string clr, string json, Func<T, ObservableCollection<int>> get, bool req = false)
        : CfgField(clr, json, CfgValueKind.IntList, req) where T : CfgObject
    {
        public override bool IsZero(CfgObject obj) => get((T)obj).Count == 0;
        public override IList GetList(CfgObject obj) => get((T)obj);
        public override bool Contains(CfgObject obj, object target) => ReferenceEquals(get((T)obj), target);

        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj)
        {
            writer.WriteStartArray();
            foreach (var item in get((T)obj))
                writer.WriteNumberValue(item);
            writer.WriteEndArray();
        }
    }

    private sealed class NestedObjectField<T, TChild>(string clr, string json, Func<T, TChild> get, bool req = false)
        : CfgField(clr, json, CfgValueKind.NestedObject, req)
        where T : CfgObject
        where TChild : CfgObject
    {
        public override bool IsZero(CfgObject obj) => IsZeroObject(get((T)obj));
        public override CfgObject GetObject(CfgObject obj) => get((T)obj);
        public override void StripNulls(CfgObject obj) => StripNullListItems(get((T)obj));
        public override bool Contains(CfgObject obj, object target) => ContainsCore(get((T)obj), target);
        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj) => WriteObject(writer, get((T)obj));
    }

    private sealed class ObjectListField<T, TItem>(string clr, string json, Func<T, ObservableCollection<TItem>> get, bool req = false)
        : CfgField(clr, json, CfgValueKind.ObjectList, req)
        where T : CfgObject
        where TItem : CfgObject
    {
        public override bool IsZero(CfgObject obj) => get((T)obj).Count == 0;
        public override IList GetList(CfgObject obj) => get((T)obj);

        public override void StripNulls(CfgObject obj)
        {
            var list = get((T)obj);
            for (var i = list.Count - 1; i >= 0; i--)
            {
                var item = list[i];
                if (item is null)
                    list.RemoveAt(i);
                else
                    StripNullListItems(item);
            }
        }

        public override bool Contains(CfgObject obj, object target)
        {
            var list = get((T)obj);
            if (ReferenceEquals(list, target))
                return true;
            foreach (var item in list)
            {
                if (item is not null && ContainsCore(item, target))
                    return true;
            }
            return false;
        }

        public override void WriteJson(Utf8JsonWriter writer, CfgObject obj)
        {
            writer.WriteStartArray();
            foreach (var item in get((T)obj))
            {
                if (item is null)
                    writer.WriteNullValue();
                else
                    WriteObject(writer, item);
            }
            writer.WriteEndArray();
        }
    }

    // -----------------------------------------------------------------------
    // Registration table (all 29 CfgObject types)
    // -----------------------------------------------------------------------

    private static CfgField Str<T>(string clr, string json, Func<T, string> get, Action<T, string> set, bool req = false, bool intOrString = false) where T : CfgObject =>
        new StringField<T>(clr, json, get, set, req, intOrString);
    private static CfgField Bool<T>(string clr, string json, Func<T, bool> get, Action<T, bool> set, bool req = false) where T : CfgObject =>
        new BoolField<T>(clr, json, get, set, req);
    private static CfgField Int<T>(string clr, string json, Func<T, int> get, Action<T, int> set, bool req = false) where T : CfgObject =>
        new IntField<T>(clr, json, get, set, req);
    private static CfgField ULong<T>(string clr, string json, Func<T, ulong> get, Action<T, ulong> set, bool req = false) where T : CfgObject =>
        new ULongField<T>(clr, json, get, set, req);
    private static CfgField StrList<T>(string clr, string json, Func<T, ObservableCollection<string>> get, bool req = false) where T : CfgObject =>
        new StringListField<T>(clr, json, get, req);
    private static CfgField IntList<T>(string clr, string json, Func<T, ObservableCollection<int>> get, bool req = false) where T : CfgObject =>
        new IntListField<T>(clr, json, get, req);
    private static CfgField Obj<T, TChild>(string clr, string json, Func<T, TChild> get, bool req = false) where T : CfgObject where TChild : CfgObject =>
        new NestedObjectField<T, TChild>(clr, json, get, req);
    private static CfgField ObjList<T, TItem>(string clr, string json, Func<T, ObservableCollection<TItem>> get, bool req = false) where T : CfgObject where TItem : CfgObject =>
        new ObjectListField<T, TItem>(clr, json, get, req);

    private static FrozenDictionary<Type, CfgTypeMeta> BuildRegistry()
    {
        var map = new Dictionary<Type, CfgTypeMeta>(29)
        {
            [typeof(ConfigFile)] = new([
                ObjList<ConfigFile, ServerConfig>(nameof(ConfigFile.Servers), "servers", static o => o.Servers),
                ObjList<ConfigFile, ClientConfig>(nameof(ConfigFile.Clients), "clients", static o => o.Clients),
                ObjList<ConfigFile, ClientGroupConfig>(nameof(ConfigFile.ClientGroups), "clientGroups", static o => o.ClientGroups),
                ObjList<ConfigFile, ResolverConfig>(nameof(ConfigFile.Dns), "dns", static o => o.Dns),
                Obj<ConfigFile, RouterConfig>(nameof(ConfigFile.Router), "router", static o => o.Router),
                Obj<ConfigFile, StatsConfig>(nameof(ConfigFile.Stats), "stats", static o => o.Stats),
                Obj<ConfigFile, ApiConfig>(nameof(ConfigFile.Api), "api", static o => o.Api),
                Obj<ConfigFile, CertStoreConfig>(nameof(ConfigFile.Certs), "certs", static o => o.Certs),
            ]),

            [typeof(StatsConfig)] = new([
                Bool<StatsConfig>(nameof(StatsConfig.Enabled), "enabled", static o => o.Enabled, static (o, v) => o.Enabled = v, req: true),
            ]),

            [typeof(ServerConfig)] = new([
                Str<ServerConfig>(nameof(ServerConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Str<ServerConfig>(nameof(ServerConfig.Protocol), "protocol", static o => o.Protocol, static (o, v) => o.Protocol = v, req: true),
                ObjList<ServerConfig, TcpListenerConfig>(nameof(ServerConfig.TcpListeners), "tcpListeners", static o => o.TcpListeners),
                ObjList<ServerConfig, UdpListenerConfig>(nameof(ServerConfig.UdpListeners), "udpListeners", static o => o.UdpListeners),
                ObjList<ServerConfig, UnixListenerConfig>(nameof(ServerConfig.UnixListeners), "unixListeners", static o => o.UnixListeners),
                Int<ServerConfig>(nameof(ServerConfig.Mtu), "mtu", static o => o.Mtu, static (o, v) => o.Mtu = v),
                Str<ServerConfig>(nameof(ServerConfig.Listen), "listen", static o => o.Listen, static (o, v) => o.Listen = v),
                Int<ServerConfig>(nameof(ServerConfig.ListenerFwmark), "listenerFwmark", static o => o.ListenerFwmark, static (o, v) => o.ListenerFwmark = v),
                Int<ServerConfig>(nameof(ServerConfig.ListenerTrafficClass), "listenerTrafficClass", static o => o.ListenerTrafficClass, static (o, v) => o.ListenerTrafficClass = v),
                Bool<ServerConfig>(nameof(ServerConfig.EnableTcp), "enableTCP", static o => o.EnableTcp, static (o, v) => o.EnableTcp = v),
                Bool<ServerConfig>(nameof(ServerConfig.ListenerTfo), "listenerTFO", static o => o.ListenerTfo, static (o, v) => o.ListenerTfo = v),
                Bool<ServerConfig>(nameof(ServerConfig.DisableInitialPayloadWait), "disableInitialPayloadWait", static o => o.DisableInitialPayloadWait, static (o, v) => o.DisableInitialPayloadWait = v),
                Bool<ServerConfig>(nameof(ServerConfig.EnableUdp), "enableUDP", static o => o.EnableUdp, static (o, v) => o.EnableUdp = v),
                Int<ServerConfig>(nameof(ServerConfig.NatTimeoutSec), "natTimeoutSec", static o => o.NatTimeoutSec, static (o, v) => o.NatTimeoutSec = v),
                Str<ServerConfig>(nameof(ServerConfig.UdpBatchMode), "udpBatchMode", static o => o.UdpBatchMode, static (o, v) => o.UdpBatchMode = v),
                Int<ServerConfig>(nameof(ServerConfig.UdpRelayBatchSize), "udpRelayBatchSize", static o => o.UdpRelayBatchSize, static (o, v) => o.UdpRelayBatchSize = v),
                Int<ServerConfig>(nameof(ServerConfig.UdpServerRecvBatchSize), "udpServerRecvBatchSize", static o => o.UdpServerRecvBatchSize, static (o, v) => o.UdpServerRecvBatchSize = v),
                Int<ServerConfig>(nameof(ServerConfig.UdpSendChannelCapacity), "udpSendChannelCapacity", static o => o.UdpSendChannelCapacity, static (o, v) => o.UdpSendChannelCapacity = v),
                Str<ServerConfig>(nameof(ServerConfig.TunnelRemoteAddress), "tunnelRemoteAddress", static o => o.TunnelRemoteAddress, static (o, v) => o.TunnelRemoteAddress = v),
                Bool<ServerConfig>(nameof(ServerConfig.TunnelUdpTargetOnly), "tunnelUDPTargetOnly", static o => o.TunnelUdpTargetOnly, static (o, v) => o.TunnelUdpTargetOnly = v),
                Bool<ServerConfig>(nameof(ServerConfig.AllowSegmentedFixedLengthHeader), "allowSegmentedFixedLengthHeader", static o => o.AllowSegmentedFixedLengthHeader, static (o, v) => o.AllowSegmentedFixedLengthHeader = v),
                Obj<ServerConfig, Socks5ServerConfig>(nameof(ServerConfig.Socks5), "socks5", static o => o.Socks5),
                Obj<ServerConfig, HttpProxyServerConfig>(nameof(ServerConfig.Http), "http", static o => o.Http),
                Str<ServerConfig>(nameof(ServerConfig.Psk), "psk", static o => o.Psk, static (o, v) => o.Psk = v),
                Str<ServerConfig>(nameof(ServerConfig.UPskStorePath), "uPSKStorePath", static o => o.UPskStorePath, static (o, v) => o.UPskStorePath = v),
                Str<ServerConfig>(nameof(ServerConfig.PaddingPolicy), "paddingPolicy", static o => o.PaddingPolicy, static (o, v) => o.PaddingPolicy = v),
                Str<ServerConfig>(nameof(ServerConfig.RejectPolicy), "rejectPolicy", static o => o.RejectPolicy, static (o, v) => o.RejectPolicy = v),
                ULong<ServerConfig>(nameof(ServerConfig.SlidingWindowFilterSize), "slidingWindowFilterSize", static o => o.SlidingWindowFilterSize, static (o, v) => o.SlidingWindowFilterSize = v),
                Str<ServerConfig>(nameof(ServerConfig.UnsafeFallbackAddress), "unsafeFallbackAddress", static o => o.UnsafeFallbackAddress, static (o, v) => o.UnsafeFallbackAddress = v),
                Str<ServerConfig>(nameof(ServerConfig.UnsafeRequestStreamPrefix), "unsafeRequestStreamPrefix", static o => o.UnsafeRequestStreamPrefix, static (o, v) => o.UnsafeRequestStreamPrefix = v),
                Str<ServerConfig>(nameof(ServerConfig.UnsafeResponseStreamPrefix), "unsafeResponseStreamPrefix", static o => o.UnsafeResponseStreamPrefix, static (o, v) => o.UnsafeResponseStreamPrefix = v),
            ]),

            [typeof(Socks5ServerConfig)] = new([
                ObjList<Socks5ServerConfig, UserInfo>(nameof(Socks5ServerConfig.Users), "users", static o => o.Users),
                Bool<Socks5ServerConfig>(nameof(Socks5ServerConfig.EnableUserPassAuth), "enableUserPassAuth", static o => o.EnableUserPassAuth, static (o, v) => o.EnableUserPassAuth = v),
            ]),

            [typeof(UserInfo)] = new([
                Str<UserInfo>(nameof(UserInfo.Username), "username", static o => o.Username, static (o, v) => o.Username = v, req: true),
                Str<UserInfo>(nameof(UserInfo.Password), "password", static o => o.Password, static (o, v) => o.Password = v, req: true),
            ]),

            [typeof(HttpProxyServerConfig)] = new([
                ObjList<HttpProxyServerConfig, UserInfo>(nameof(HttpProxyServerConfig.Users), "users", static o => o.Users),
                Str<HttpProxyServerConfig>(nameof(HttpProxyServerConfig.CertList), "certList", static o => o.CertList, static (o, v) => o.CertList = v),
                Str<HttpProxyServerConfig>(nameof(HttpProxyServerConfig.ClientCas), "clientCAs", static o => o.ClientCas, static (o, v) => o.ClientCas = v),
                ObjList<HttpProxyServerConfig, EncryptedClientHelloKey>(nameof(HttpProxyServerConfig.EncryptedClientHelloKeys), "encryptedClientHelloKeys", static o => o.EncryptedClientHelloKeys),
                Bool<HttpProxyServerConfig>(nameof(HttpProxyServerConfig.EnableBasicAuth), "enableBasicAuth", static o => o.EnableBasicAuth, static (o, v) => o.EnableBasicAuth = v),
                Bool<HttpProxyServerConfig>(nameof(HttpProxyServerConfig.EnableTls), "enableTLS", static o => o.EnableTls, static (o, v) => o.EnableTls = v),
                Bool<HttpProxyServerConfig>(nameof(HttpProxyServerConfig.RequireAndVerifyClientCert), "requireAndVerifyClientCert", static o => o.RequireAndVerifyClientCert, static (o, v) => o.RequireAndVerifyClientCert = v),
            ]),

            [typeof(EncryptedClientHelloKey)] = new([
                Str<EncryptedClientHelloKey>(nameof(EncryptedClientHelloKey.Config), "config", static o => o.Config, static (o, v) => o.Config = v, req: true),
                Str<EncryptedClientHelloKey>(nameof(EncryptedClientHelloKey.PrivateKey), "privateKey", static o => o.PrivateKey, static (o, v) => o.PrivateKey = v, req: true),
                Bool<EncryptedClientHelloKey>(nameof(EncryptedClientHelloKey.SendAsRetry), "sendAsRetry", static o => o.SendAsRetry, static (o, v) => o.SendAsRetry = v, req: true),
            ]),

            [typeof(TcpListenerConfig)] = new([
                Str<TcpListenerConfig>(nameof(TcpListenerConfig.Network), "network", static o => o.Network, static (o, v) => o.Network = v, req: true),
                Str<TcpListenerConfig>(nameof(TcpListenerConfig.Address), "address", static o => o.Address, static (o, v) => o.Address = v, req: true),
                Int<TcpListenerConfig>(nameof(TcpListenerConfig.Fwmark), "fwmark", static o => o.Fwmark, static (o, v) => o.Fwmark = v),
                Int<TcpListenerConfig>(nameof(TcpListenerConfig.TrafficClass), "trafficClass", static o => o.TrafficClass, static (o, v) => o.TrafficClass = v),
                Bool<TcpListenerConfig>(nameof(TcpListenerConfig.ReusePort), "reusePort", static o => o.ReusePort, static (o, v) => o.ReusePort = v),
                Str<TcpListenerConfig>(nameof(TcpListenerConfig.PathMtuDiscovery), "pathMTUDiscovery", static o => o.PathMtuDiscovery, static (o, v) => o.PathMtuDiscovery = v),
                Bool<TcpListenerConfig>(nameof(TcpListenerConfig.FastOpen), "fastOpen", static o => o.FastOpen, static (o, v) => o.FastOpen = v),
                Bool<TcpListenerConfig>(nameof(TcpListenerConfig.FastOpenFallback), "fastOpenFallback", static o => o.FastOpenFallback, static (o, v) => o.FastOpenFallback = v),
                Bool<TcpListenerConfig>(nameof(TcpListenerConfig.Multipath), "multipath", static o => o.Multipath, static (o, v) => o.Multipath = v),
                Int<TcpListenerConfig>(nameof(TcpListenerConfig.FastOpenBacklog), "fastOpenBacklog", static o => o.FastOpenBacklog, static (o, v) => o.FastOpenBacklog = v),
                Int<TcpListenerConfig>(nameof(TcpListenerConfig.DeferAcceptSecs), "deferAcceptSecs", static o => o.DeferAcceptSecs, static (o, v) => o.DeferAcceptSecs = v),
                Int<TcpListenerConfig>(nameof(TcpListenerConfig.UserTimeoutMsecs), "userTimeoutMsecs", static o => o.UserTimeoutMsecs, static (o, v) => o.UserTimeoutMsecs = v),
                Bool<TcpListenerConfig>(nameof(TcpListenerConfig.DisableInitialPayloadWait), "disableInitialPayloadWait", static o => o.DisableInitialPayloadWait, static (o, v) => o.DisableInitialPayloadWait = v),
                Str<TcpListenerConfig>(nameof(TcpListenerConfig.InitialPayloadWaitTimeout), "initialPayloadWaitTimeout", static o => o.InitialPayloadWaitTimeout, static (o, v) => o.InitialPayloadWaitTimeout = v),
                Int<TcpListenerConfig>(nameof(TcpListenerConfig.InitialPayloadWaitBufferSize), "initialPayloadWaitBufferSize", static o => o.InitialPayloadWaitBufferSize, static (o, v) => o.InitialPayloadWaitBufferSize = v),
            ]),

            [typeof(UdpListenerConfig)] = new([
                Str<UdpListenerConfig>(nameof(UdpListenerConfig.Network), "network", static o => o.Network, static (o, v) => o.Network = v, req: true),
                Str<UdpListenerConfig>(nameof(UdpListenerConfig.Address), "address", static o => o.Address, static (o, v) => o.Address = v, req: true),
                Int<UdpListenerConfig>(nameof(UdpListenerConfig.Fwmark), "fwmark", static o => o.Fwmark, static (o, v) => o.Fwmark = v),
                Int<UdpListenerConfig>(nameof(UdpListenerConfig.TrafficClass), "trafficClass", static o => o.TrafficClass, static (o, v) => o.TrafficClass = v),
                Bool<UdpListenerConfig>(nameof(UdpListenerConfig.ReusePort), "reusePort", static o => o.ReusePort, static (o, v) => o.ReusePort = v),
                Str<UdpListenerConfig>(nameof(UdpListenerConfig.PathMtuDiscovery), "pathMTUDiscovery", static o => o.PathMtuDiscovery, static (o, v) => o.PathMtuDiscovery = v),
                Str<UdpListenerConfig>(nameof(UdpListenerConfig.BatchMode), "batchMode", static o => o.BatchMode, static (o, v) => o.BatchMode = v),
                Int<UdpListenerConfig>(nameof(UdpListenerConfig.RelayBatchSize), "relayBatchSize", static o => o.RelayBatchSize, static (o, v) => o.RelayBatchSize = v),
                Int<UdpListenerConfig>(nameof(UdpListenerConfig.ServerRecvBatchSize), "serverRecvBatchSize", static o => o.ServerRecvBatchSize, static (o, v) => o.ServerRecvBatchSize = v),
                Int<UdpListenerConfig>(nameof(UdpListenerConfig.SendChannelCapacity), "sendChannelCapacity", static o => o.SendChannelCapacity, static (o, v) => o.SendChannelCapacity = v),
                Str<UdpListenerConfig>(nameof(UdpListenerConfig.NatTimeout), "natTimeout", static o => o.NatTimeout, static (o, v) => o.NatTimeout = v),
                Bool<UdpListenerConfig>(nameof(UdpListenerConfig.AllowFragmentation), "allowFragmentation", static o => o.AllowFragmentation, static (o, v) => o.AllowFragmentation = v),
            ]),

            [typeof(UnixListenerConfig)] = new([
                Str<UnixListenerConfig>(nameof(UnixListenerConfig.Network), "network", static o => o.Network, static (o, v) => o.Network = v, req: true),
                Str<UnixListenerConfig>(nameof(UnixListenerConfig.Address), "address", static o => o.Address, static (o, v) => o.Address = v, req: true),
                Str<UnixListenerConfig>(nameof(UnixListenerConfig.Owner), "owner", static o => o.Owner, static (o, v) => o.Owner = v, intOrString: true),
                Str<UnixListenerConfig>(nameof(UnixListenerConfig.Group), "group", static o => o.Group, static (o, v) => o.Group = v, intOrString: true),
                Str<UnixListenerConfig>(nameof(UnixListenerConfig.Mode), "mode", static o => o.Mode, static (o, v) => o.Mode = v),
                Bool<UnixListenerConfig>(nameof(UnixListenerConfig.DisableInitialPayloadWait), "disableInitialPayloadWait", static o => o.DisableInitialPayloadWait, static (o, v) => o.DisableInitialPayloadWait = v),
                Str<UnixListenerConfig>(nameof(UnixListenerConfig.InitialPayloadWaitTimeout), "initialPayloadWaitTimeout", static o => o.InitialPayloadWaitTimeout, static (o, v) => o.InitialPayloadWaitTimeout = v),
                Int<UnixListenerConfig>(nameof(UnixListenerConfig.InitialPayloadWaitBufferSize), "initialPayloadWaitBufferSize", static o => o.InitialPayloadWaitBufferSize, static (o, v) => o.InitialPayloadWaitBufferSize = v),
            ]),

            [typeof(ClientConfig)] = new([
                Str<ClientConfig>(nameof(ClientConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Str<ClientConfig>(nameof(ClientConfig.Protocol), "protocol", static o => o.Protocol, static (o, v) => o.Protocol = v, req: true),
                Str<ClientConfig>(nameof(ClientConfig.Network), "network", static o => o.Network, static (o, v) => o.Network = v),
                Str<ClientConfig>(nameof(ClientConfig.Endpoint), "endpoint", static o => o.Endpoint, static (o, v) => o.Endpoint = v),
                Str<ClientConfig>(nameof(ClientConfig.TcpAddress), "tcpAddress", static o => o.TcpAddress, static (o, v) => o.TcpAddress = v),
                Str<ClientConfig>(nameof(ClientConfig.UdpAddress), "udpAddress", static o => o.UdpAddress, static (o, v) => o.UdpAddress = v),
                Str<ClientConfig>(nameof(ClientConfig.OverrideResolverDialAddress), "overrideResolverDialAddress", static o => o.OverrideResolverDialAddress, static (o, v) => o.OverrideResolverDialAddress = v),
                Int<ClientConfig>(nameof(ClientConfig.DialerFwmark), "dialerFwmark", static o => o.DialerFwmark, static (o, v) => o.DialerFwmark = v),
                Int<ClientConfig>(nameof(ClientConfig.DialerTrafficClass), "dialerTrafficClass", static o => o.DialerTrafficClass, static (o, v) => o.DialerTrafficClass = v),
                Bool<ClientConfig>(nameof(ClientConfig.EnableTcp), "enableTCP", static o => o.EnableTcp, static (o, v) => o.EnableTcp = v),
                Str<ClientConfig>(nameof(ClientConfig.TcpPathMtuDiscovery), "tcpPathMTUDiscovery", static o => o.TcpPathMtuDiscovery, static (o, v) => o.TcpPathMtuDiscovery = v),
                Bool<ClientConfig>(nameof(ClientConfig.DialerTfo), "dialerTFO", static o => o.DialerTfo, static (o, v) => o.DialerTfo = v),
                Bool<ClientConfig>(nameof(ClientConfig.TcpFastOpenFallback), "tcpFastOpenFallback", static o => o.TcpFastOpenFallback, static (o, v) => o.TcpFastOpenFallback = v),
                Bool<ClientConfig>(nameof(ClientConfig.MultipathTcp), "multipathTCP", static o => o.MultipathTcp, static (o, v) => o.MultipathTcp = v),
                Bool<ClientConfig>(nameof(ClientConfig.AllowSegmentedFixedLengthHeader), "allowSegmentedFixedLengthHeader", static o => o.AllowSegmentedFixedLengthHeader, static (o, v) => o.AllowSegmentedFixedLengthHeader = v),
                Bool<ClientConfig>(nameof(ClientConfig.EnableUdp), "enableUDP", static o => o.EnableUdp, static (o, v) => o.EnableUdp = v),
                Str<ClientConfig>(nameof(ClientConfig.UdpPathMtuDiscovery), "udpPathMTUDiscovery", static o => o.UdpPathMtuDiscovery, static (o, v) => o.UdpPathMtuDiscovery = v),
                Bool<ClientConfig>(nameof(ClientConfig.AllowFragmentation), "allowFragmentation", static o => o.AllowFragmentation, static (o, v) => o.AllowFragmentation = v),
                Int<ClientConfig>(nameof(ClientConfig.Mtu), "mtu", static o => o.Mtu, static (o, v) => o.Mtu = v),
                Obj<ClientConfig, Socks5ClientConfig>(nameof(ClientConfig.Socks5), "socks5", static o => o.Socks5),
                Obj<ClientConfig, HttpProxyClientConfig>(nameof(ClientConfig.Http), "http", static o => o.Http),
                Str<ClientConfig>(nameof(ClientConfig.Psk), "psk", static o => o.Psk, static (o, v) => o.Psk = v),
                StrList<ClientConfig>(nameof(ClientConfig.IPsks), "iPSKs", static o => o.IPsks),
                Str<ClientConfig>(nameof(ClientConfig.PaddingPolicy), "paddingPolicy", static o => o.PaddingPolicy, static (o, v) => o.PaddingPolicy = v),
                ULong<ClientConfig>(nameof(ClientConfig.SlidingWindowFilterSize), "slidingWindowFilterSize", static o => o.SlidingWindowFilterSize, static (o, v) => o.SlidingWindowFilterSize = v),
                Str<ClientConfig>(nameof(ClientConfig.UnsafeRequestStreamPrefix), "unsafeRequestStreamPrefix", static o => o.UnsafeRequestStreamPrefix, static (o, v) => o.UnsafeRequestStreamPrefix = v),
                Str<ClientConfig>(nameof(ClientConfig.UnsafeResponseStreamPrefix), "unsafeResponseStreamPrefix", static o => o.UnsafeResponseStreamPrefix, static (o, v) => o.UnsafeResponseStreamPrefix = v),
            ]),

            [typeof(Socks5ClientConfig)] = new([
                Str<Socks5ClientConfig>(nameof(Socks5ClientConfig.Username), "username", static o => o.Username, static (o, v) => o.Username = v),
                Str<Socks5ClientConfig>(nameof(Socks5ClientConfig.Password), "password", static o => o.Password, static (o, v) => o.Password = v),
                Bool<Socks5ClientConfig>(nameof(Socks5ClientConfig.EnableUserPassAuth), "enableUserPassAuth", static o => o.EnableUserPassAuth, static (o, v) => o.EnableUserPassAuth = v),
            ]),

            [typeof(HttpProxyClientConfig)] = new([
                Str<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.CertList), "certList", static o => o.CertList, static (o, v) => o.CertList = v),
                Str<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.RootCas), "rootCAs", static o => o.RootCas, static (o, v) => o.RootCas = v),
                Str<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.ServerName), "serverName", static o => o.ServerName, static (o, v) => o.ServerName = v),
                Str<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.EchConfigList), "echConfigList", static o => o.EchConfigList, static (o, v) => o.EchConfigList = v),
                Str<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.Username), "username", static o => o.Username, static (o, v) => o.Username = v),
                Str<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.Password), "password", static o => o.Password, static (o, v) => o.Password = v),
                Bool<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.UseTls), "useTLS", static o => o.UseTls, static (o, v) => o.UseTls = v),
                Bool<HttpProxyClientConfig>(nameof(HttpProxyClientConfig.UseBasicAuth), "useBasicAuth", static o => o.UseBasicAuth, static (o, v) => o.UseBasicAuth = v),
            ]),

            [typeof(ClientGroupConfig)] = new([
                Str<ClientGroupConfig>(nameof(ClientGroupConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Obj<ClientGroupConfig, TcpClientSelection>(nameof(ClientGroupConfig.Tcp), "tcp", static o => o.Tcp),
                Obj<ClientGroupConfig, UdpClientSelection>(nameof(ClientGroupConfig.Udp), "udp", static o => o.Udp),
            ]),

            [typeof(TcpClientSelection)] = new([
                Str<TcpClientSelection>(nameof(TcpClientSelection.Policy), "policy", static o => o.Policy, static (o, v) => o.Policy = v, req: true),
                StrList<TcpClientSelection>(nameof(TcpClientSelection.Clients), "clients", static o => o.Clients, req: true),
                Obj<TcpClientSelection, TcpProbeConfig>(nameof(TcpClientSelection.Probe), "probe", static o => o.Probe),
            ]),

            [typeof(UdpClientSelection)] = new([
                Str<UdpClientSelection>(nameof(UdpClientSelection.Policy), "policy", static o => o.Policy, static (o, v) => o.Policy = v, req: true),
                StrList<UdpClientSelection>(nameof(UdpClientSelection.Clients), "clients", static o => o.Clients, req: true),
                Obj<UdpClientSelection, UdpProbeConfig>(nameof(UdpClientSelection.Probe), "probe", static o => o.Probe),
            ]),

            [typeof(TcpProbeConfig)] = new([
                Str<TcpProbeConfig>(nameof(TcpProbeConfig.Timeout), "timeout", static o => o.Timeout, static (o, v) => o.Timeout = v),
                Str<TcpProbeConfig>(nameof(TcpProbeConfig.Interval), "interval", static o => o.Interval, static (o, v) => o.Interval = v),
                Int<TcpProbeConfig>(nameof(TcpProbeConfig.Concurrency), "concurrency", static o => o.Concurrency, static (o, v) => o.Concurrency = v),
                Str<TcpProbeConfig>(nameof(TcpProbeConfig.Address), "address", static o => o.Address, static (o, v) => o.Address = v),
                Str<TcpProbeConfig>(nameof(TcpProbeConfig.EscapedPath), "escapedPath", static o => o.EscapedPath, static (o, v) => o.EscapedPath = v),
                Str<TcpProbeConfig>(nameof(TcpProbeConfig.Host), "host", static o => o.Host, static (o, v) => o.Host = v),
            ]),

            [typeof(UdpProbeConfig)] = new([
                Str<UdpProbeConfig>(nameof(UdpProbeConfig.Timeout), "timeout", static o => o.Timeout, static (o, v) => o.Timeout = v),
                Str<UdpProbeConfig>(nameof(UdpProbeConfig.Interval), "interval", static o => o.Interval, static (o, v) => o.Interval = v),
                Int<UdpProbeConfig>(nameof(UdpProbeConfig.Concurrency), "concurrency", static o => o.Concurrency, static (o, v) => o.Concurrency = v),
                Str<UdpProbeConfig>(nameof(UdpProbeConfig.Address), "address", static o => o.Address, static (o, v) => o.Address = v),
            ]),

            [typeof(ResolverConfig)] = new([
                Str<ResolverConfig>(nameof(ResolverConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Str<ResolverConfig>(nameof(ResolverConfig.Type), "type", static o => o.Type, static (o, v) => o.Type = v),
                Str<ResolverConfig>(nameof(ResolverConfig.AddrPort), "addrPort", static o => o.AddrPort, static (o, v) => o.AddrPort = v),
                Str<ResolverConfig>(nameof(ResolverConfig.TcpClientName), "tcpClientName", static o => o.TcpClientName, static (o, v) => o.TcpClientName = v),
                Str<ResolverConfig>(nameof(ResolverConfig.UdpClientName), "udpClientName", static o => o.UdpClientName, static (o, v) => o.UdpClientName = v),
                Int<ResolverConfig>(nameof(ResolverConfig.CacheSize), "cacheSize", static o => o.CacheSize, static (o, v) => o.CacheSize = v),
            ]),

            [typeof(RouterConfig)] = new([
                Str<RouterConfig>(nameof(RouterConfig.DefaultTcpClientName), "defaultTCPClientName", static o => o.DefaultTcpClientName, static (o, v) => o.DefaultTcpClientName = v),
                Str<RouterConfig>(nameof(RouterConfig.DefaultUdpClientName), "defaultUDPClientName", static o => o.DefaultUdpClientName, static (o, v) => o.DefaultUdpClientName = v),
                Str<RouterConfig>(nameof(RouterConfig.GeoLite2CountryDbPath), "geoLite2CountryDbPath", static o => o.GeoLite2CountryDbPath, static (o, v) => o.GeoLite2CountryDbPath = v),
                ObjList<RouterConfig, DomainSetConfig>(nameof(RouterConfig.DomainSets), "domainSets", static o => o.DomainSets),
                ObjList<RouterConfig, PrefixSetConfig>(nameof(RouterConfig.PrefixSets), "prefixSets", static o => o.PrefixSets),
                ObjList<RouterConfig, RouteConfig>(nameof(RouterConfig.Routes), "routes", static o => o.Routes),
            ]),

            [typeof(DomainSetConfig)] = new([
                Str<DomainSetConfig>(nameof(DomainSetConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Str<DomainSetConfig>(nameof(DomainSetConfig.Type), "type", static o => o.Type, static (o, v) => o.Type = v),
                Str<DomainSetConfig>(nameof(DomainSetConfig.Path), "path", static o => o.Path, static (o, v) => o.Path = v, req: true),
            ]),

            [typeof(PrefixSetConfig)] = new([
                Str<PrefixSetConfig>(nameof(PrefixSetConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Str<PrefixSetConfig>(nameof(PrefixSetConfig.Path), "path", static o => o.Path, static (o, v) => o.Path = v, req: true),
            ]),

            [typeof(RouteConfig)] = new([
                Str<RouteConfig>(nameof(RouteConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                Str<RouteConfig>(nameof(RouteConfig.Network), "network", static o => o.Network, static (o, v) => o.Network = v),
                Str<RouteConfig>(nameof(RouteConfig.Client), "client", static o => o.Client, static (o, v) => o.Client = v, req: true),
                Str<RouteConfig>(nameof(RouteConfig.Resolver), "resolver", static o => o.Resolver, static (o, v) => o.Resolver = v),
                StrList<RouteConfig>(nameof(RouteConfig.FromServers), "fromServers", static o => o.FromServers),
                StrList<RouteConfig>(nameof(RouteConfig.FromUsers), "fromUsers", static o => o.FromUsers),
                IntList<RouteConfig>(nameof(RouteConfig.FromPorts), "fromPorts", static o => o.FromPorts),
                Str<RouteConfig>(nameof(RouteConfig.FromPortRanges), "fromPortRanges", static o => o.FromPortRanges, static (o, v) => o.FromPortRanges = v),
                StrList<RouteConfig>(nameof(RouteConfig.FromPrefixes), "fromPrefixes", static o => o.FromPrefixes),
                StrList<RouteConfig>(nameof(RouteConfig.FromPrefixSets), "fromPrefixSets", static o => o.FromPrefixSets),
                StrList<RouteConfig>(nameof(RouteConfig.FromGeoIpCountries), "fromGeoIPCountries", static o => o.FromGeoIpCountries),
                IntList<RouteConfig>(nameof(RouteConfig.ToPorts), "toPorts", static o => o.ToPorts),
                Str<RouteConfig>(nameof(RouteConfig.ToPortRanges), "toPortRanges", static o => o.ToPortRanges, static (o, v) => o.ToPortRanges = v),
                StrList<RouteConfig>(nameof(RouteConfig.ToDomains), "toDomains", static o => o.ToDomains),
                StrList<RouteConfig>(nameof(RouteConfig.ToDomainSets), "toDomainSets", static o => o.ToDomainSets),
                StrList<RouteConfig>(nameof(RouteConfig.ToMatchedDomainExpectedPrefixes), "toMatchedDomainExpectedPrefixes", static o => o.ToMatchedDomainExpectedPrefixes),
                StrList<RouteConfig>(nameof(RouteConfig.ToMatchedDomainExpectedPrefixSets), "toMatchedDomainExpectedPrefixSets", static o => o.ToMatchedDomainExpectedPrefixSets),
                StrList<RouteConfig>(nameof(RouteConfig.ToMatchedDomainExpectedGeoIpCountries), "toMatchedDomainExpectedGeoIPCountries", static o => o.ToMatchedDomainExpectedGeoIpCountries),
                StrList<RouteConfig>(nameof(RouteConfig.ToPrefixes), "toPrefixes", static o => o.ToPrefixes),
                StrList<RouteConfig>(nameof(RouteConfig.ToPrefixSets), "toPrefixSets", static o => o.ToPrefixSets),
                StrList<RouteConfig>(nameof(RouteConfig.ToGeoIpCountries), "toGeoIPCountries", static o => o.ToGeoIpCountries),
                Bool<RouteConfig>(nameof(RouteConfig.DisableNameResolutionForIpRules), "disableNameResolutionForIPRules", static o => o.DisableNameResolutionForIpRules, static (o, v) => o.DisableNameResolutionForIpRules = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertFromServers), "invertFromServers", static o => o.InvertFromServers, static (o, v) => o.InvertFromServers = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertFromUsers), "invertFromUsers", static o => o.InvertFromUsers, static (o, v) => o.InvertFromUsers = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertFromPrefixes), "invertFromPrefixes", static o => o.InvertFromPrefixes, static (o, v) => o.InvertFromPrefixes = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertFromGeoIpCountries), "invertFromGeoIPCountries", static o => o.InvertFromGeoIpCountries, static (o, v) => o.InvertFromGeoIpCountries = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertFromPorts), "invertFromPorts", static o => o.InvertFromPorts, static (o, v) => o.InvertFromPorts = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertToDomains), "invertToDomains", static o => o.InvertToDomains, static (o, v) => o.InvertToDomains = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertToMatchedDomainExpectedPrefixes), "invertToMatchedDomainExpectedPrefixes", static o => o.InvertToMatchedDomainExpectedPrefixes, static (o, v) => o.InvertToMatchedDomainExpectedPrefixes = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertToMatchedDomainExpectedGeoIpCountries), "invertToMatchedDomainExpectedGeoIPCountries", static o => o.InvertToMatchedDomainExpectedGeoIpCountries, static (o, v) => o.InvertToMatchedDomainExpectedGeoIpCountries = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertToPrefixes), "invertToPrefixes", static o => o.InvertToPrefixes, static (o, v) => o.InvertToPrefixes = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertToGeoIpCountries), "invertToGeoIPCountries", static o => o.InvertToGeoIpCountries, static (o, v) => o.InvertToGeoIpCountries = v),
                Bool<RouteConfig>(nameof(RouteConfig.InvertToPorts), "invertToPorts", static o => o.InvertToPorts, static (o, v) => o.InvertToPorts = v),
            ]),

            [typeof(ApiConfig)] = new([
                Bool<ApiConfig>(nameof(ApiConfig.Enabled), "enabled", static o => o.Enabled, static (o, v) => o.Enabled = v, req: true),
                Bool<ApiConfig>(nameof(ApiConfig.DebugPprof), "debugPprof", static o => o.DebugPprof, static (o, v) => o.DebugPprof = v),
                StrList<ApiConfig>(nameof(ApiConfig.TrustedProxies), "trustedProxies", static o => o.TrustedProxies),
                Str<ApiConfig>(nameof(ApiConfig.RealIpHeaderKey), "realIPHeaderKey", static o => o.RealIpHeaderKey, static (o, v) => o.RealIpHeaderKey = v),
                Str<ApiConfig>(nameof(ApiConfig.StaticPath), "staticPath", static o => o.StaticPath, static (o, v) => o.StaticPath = v),
                Str<ApiConfig>(nameof(ApiConfig.SecretPath), "secretPath", static o => o.SecretPath, static (o, v) => o.SecretPath = v),
                ObjList<ApiConfig, ApiListenerConfig>(nameof(ApiConfig.Listeners), "listeners", static o => o.Listeners, req: true),
            ]),

            [typeof(ApiListenerConfig)] = new([
                Str<ApiListenerConfig>(nameof(ApiListenerConfig.Network), "network", static o => o.Network, static (o, v) => o.Network = v, req: true),
                Str<ApiListenerConfig>(nameof(ApiListenerConfig.Address), "address", static o => o.Address, static (o, v) => o.Address = v, req: true),
                Int<ApiListenerConfig>(nameof(ApiListenerConfig.Fwmark), "fwmark", static o => o.Fwmark, static (o, v) => o.Fwmark = v),
                Int<ApiListenerConfig>(nameof(ApiListenerConfig.TrafficClass), "trafficClass", static o => o.TrafficClass, static (o, v) => o.TrafficClass = v),
                Int<ApiListenerConfig>(nameof(ApiListenerConfig.FastOpenBacklog), "fastOpenBacklog", static o => o.FastOpenBacklog, static (o, v) => o.FastOpenBacklog = v),
                Int<ApiListenerConfig>(nameof(ApiListenerConfig.DeferAcceptSecs), "deferAcceptSecs", static o => o.DeferAcceptSecs, static (o, v) => o.DeferAcceptSecs = v),
                Int<ApiListenerConfig>(nameof(ApiListenerConfig.UserTimeoutMsecs), "userTimeoutMsecs", static o => o.UserTimeoutMsecs, static (o, v) => o.UserTimeoutMsecs = v),
                Str<ApiListenerConfig>(nameof(ApiListenerConfig.CertList), "certList", static o => o.CertList, static (o, v) => o.CertList = v),
                Str<ApiListenerConfig>(nameof(ApiListenerConfig.ClientCas), "clientCAs", static o => o.ClientCas, static (o, v) => o.ClientCas = v),
                ObjList<ApiListenerConfig, EncryptedClientHelloKey>(nameof(ApiListenerConfig.EncryptedClientHelloKeys), "encryptedClientHelloKeys", static o => o.EncryptedClientHelloKeys),
                Bool<ApiListenerConfig>(nameof(ApiListenerConfig.EnableTls), "enableTLS", static o => o.EnableTls, static (o, v) => o.EnableTls = v),
                Bool<ApiListenerConfig>(nameof(ApiListenerConfig.RequireAndVerifyClientCert), "requireAndVerifyClientCert", static o => o.RequireAndVerifyClientCert, static (o, v) => o.RequireAndVerifyClientCert = v),
                Bool<ApiListenerConfig>(nameof(ApiListenerConfig.ReusePort), "reusePort", static o => o.ReusePort, static (o, v) => o.ReusePort = v),
                Bool<ApiListenerConfig>(nameof(ApiListenerConfig.FastOpen), "fastOpen", static o => o.FastOpen, static (o, v) => o.FastOpen = v),
                Bool<ApiListenerConfig>(nameof(ApiListenerConfig.FastOpenFallback), "fastOpenFallback", static o => o.FastOpenFallback, static (o, v) => o.FastOpenFallback = v),
                Bool<ApiListenerConfig>(nameof(ApiListenerConfig.Multipath), "multipath", static o => o.Multipath, static (o, v) => o.Multipath = v),
            ]),

            [typeof(CertStoreConfig)] = new([
                ObjList<CertStoreConfig, CertListConfig>(nameof(CertStoreConfig.CertLists), "certLists", static o => o.CertLists),
                ObjList<CertStoreConfig, X509PoolConfig>(nameof(CertStoreConfig.X509CertPools), "x509CertPools", static o => o.X509CertPools),
            ]),

            [typeof(CertListConfig)] = new([
                Str<CertListConfig>(nameof(CertListConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                ObjList<CertListConfig, CertConfig>(nameof(CertListConfig.Certs), "certs", static o => o.Certs, req: true),
                Bool<CertListConfig>(nameof(CertListConfig.Reloadable), "reloadable", static o => o.Reloadable, static (o, v) => o.Reloadable = v),
            ]),

            [typeof(CertConfig)] = new([
                Str<CertConfig>(nameof(CertConfig.CertPath), "certPath", static o => o.CertPath, static (o, v) => o.CertPath = v, req: true),
                Str<CertConfig>(nameof(CertConfig.KeyPath), "keyPath", static o => o.KeyPath, static (o, v) => o.KeyPath = v, req: true),
            ]),

            [typeof(X509PoolConfig)] = new([
                Str<X509PoolConfig>(nameof(X509PoolConfig.Name), "name", static o => o.Name, static (o, v) => o.Name = v, req: true),
                StrList<X509PoolConfig>(nameof(X509PoolConfig.CertPaths), "certPaths", static o => o.CertPaths, req: true),
            ]),
        };

        return map.ToFrozenDictionary();
    }
}
