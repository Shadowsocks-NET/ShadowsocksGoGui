using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ShadowsocksGoGui.Models;

/// <summary>Marks a JSON member that shadowsocks-go always marshals (no <c>omitzero</c>).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class CfgRequiredAttribute : Attribute;

/// <summary>
/// Deserializes shadowsocks-go <c>jsoncfg.IntOrString</c> fields (which may be encoded as either
/// a JSON string or a JSON integer) into string model properties.
/// </summary>
internal sealed class IntOrStringJsonConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString() ?? "",
            JsonTokenType.Number => reader.TryGetInt64(out var i)
                ? i.ToString(CultureInfo.InvariantCulture)
                : reader.HasValueSequence
                    ? Encoding.UTF8.GetString(reader.ValueSequence)
                    : Encoding.UTF8.GetString(reader.ValueSpan),
            JsonTokenType.Null => "",
            _ => throw new JsonException($"Expected string or integer, got {reader.TokenType}."),
        };
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}

/// <summary>Base class for every object that maps to a shadowsocks-go JSON object.</summary>
public abstract class CfgObject : ObservableObject
{
    [ThreadStatic]
    private static int _suppressAnyChangedDepth;

    /// <summary>Raised whenever any config object property changes (used for live validation and pickers).</summary>
    public static event EventHandler? AnyChanged;

    internal static IDisposable SuppressAnyChanged()
    {
        _suppressAnyChangedDepth++;
        return new SuppressScope();
    }

    private sealed class SuppressScope : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _suppressAnyChangedDepth--;
        }
    }

    /// <summary>Preserves JSON members that are unknown to the editor so saving never loses data.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_suppressAnyChangedDepth == 0)
            AnyChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseAnyChanged()
    {
        if (_suppressAnyChangedDepth == 0)
            AnyChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class ConfigFile : CfgObject
{
    private ObservableCollection<ServerConfig> _servers = new();
    private ObservableCollection<ClientConfig> _clients = new();
    private ObservableCollection<ClientGroupConfig> _clientGroups = new();
    private ObservableCollection<ResolverConfig> _dns = new();
    private RouterConfig _router = new();
    private StatsConfig _stats = new();
    private ApiConfig _api = new();
    private CertStoreConfig _certs = new();

    [JsonPropertyName("servers")]
    public ObservableCollection<ServerConfig> Servers { get => _servers; set => SetProperty(ref _servers, value ?? new()); }

    [JsonPropertyName("clients")]
    public ObservableCollection<ClientConfig> Clients { get => _clients; set => SetProperty(ref _clients, value ?? new()); }

    [JsonPropertyName("clientGroups")]
    public ObservableCollection<ClientGroupConfig> ClientGroups { get => _clientGroups; set => SetProperty(ref _clientGroups, value ?? new()); }

    [JsonPropertyName("dns")]
    public ObservableCollection<ResolverConfig> Dns { get => _dns; set => SetProperty(ref _dns, value ?? new()); }

    [JsonPropertyName("router")]
    public RouterConfig Router { get => _router; set => SetProperty(ref _router, value ?? new()); }

    [JsonPropertyName("stats")]
    public StatsConfig Stats { get => _stats; set => SetProperty(ref _stats, value ?? new()); }

    [JsonPropertyName("api")]
    public ApiConfig Api { get => _api; set => SetProperty(ref _api, value ?? new()); }

    [JsonPropertyName("certs")]
    public CertStoreConfig Certs { get => _certs; set => SetProperty(ref _certs, value ?? new()); }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, System.Reflection.PropertyInfo[]> ChildPropsCache = new();

    private static System.Reflection.PropertyInfo[] GetChildProperties(Type type) =>
        ChildPropsCache.GetOrAdd(type, static t =>
        {
            var props = t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            var list = new List<System.Reflection.PropertyInfo>(props.Length);
            foreach (var prop in props)
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
                    continue;
                if (prop.IsDefined(typeof(JsonExtensionDataAttribute), inherit: true))
                    continue;
                var pt = prop.PropertyType;
                if (pt.IsValueType || pt == typeof(string) || pt == typeof(JsonElement))
                    continue;
                list.Add(prop);
            }
            return list.ToArray();
        });

    /// <summary>True when <paramref name="target"/> is this configuration object or any object it owns.</summary>
    public bool Contains(object? target)
    {
        if (target is null)
            return false;
        if (ReferenceEquals(this, target))
            return true;
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return ContainsCore(this, target, visited);
    }

    private static bool ContainsCore(object? node, object target, HashSet<object> visited)
    {
        if (node is null)
            return false;
        if (ReferenceEquals(node, target))
            return true;
        if (node is string or JsonElement || node.GetType().IsValueType)
            return false;
        if (!visited.Add(node))
            return false;

        if (node is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
                if (ContainsCore(item, target, visited))
                    return true;
            return false;
        }

        if (node is CfgObject)
        {
            foreach (var prop in GetChildProperties(node.GetType()))
            {
                object? value;
                try { value = prop.GetValue(node); }
                catch { continue; }
                if (ContainsCore(value, target, visited))
                    return true;
            }
        }
        return false;
    }
}

/// <summary>Obsolete global stats switch (kept for compatibility; use <c>api.enabled</c> instead).</summary>
public sealed class StatsConfig : CfgObject
{
    private bool _enabled;

    [JsonPropertyName("enabled")]
    [CfgRequired]
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
}

// ---------------------------------------------------------------------------
// Servers and listeners
// ---------------------------------------------------------------------------

public sealed class ServerConfig : CfgObject
{
    private string _name = "";
    private string _protocol = "2022-blake3-aes-128-gcm";
    private ObservableCollection<TcpListenerConfig> _tcpListeners = new();
    private ObservableCollection<UdpListenerConfig> _udpListeners = new();
    private ObservableCollection<UnixListenerConfig> _unixListeners = new();
    private int _mtu = 1492;
    private string _listen = "";
    private int _listenerFwmark;
    private int _listenerTrafficClass;
    private bool _enableTcp;
    private bool _listenerTfo;
    private bool _disableInitialPayloadWait;
    private bool _enableUdp;
    private int _natTimeoutSec;
    private string _udpBatchMode = "";
    private int _udpRelayBatchSize;
    private int _udpServerRecvBatchSize;
    private int _udpSendChannelCapacity;
    private string _tunnelRemoteAddress = "";
    private bool _tunnelUdpTargetOnly;
    private bool _allowSegmentedFixedLengthHeader;
    private Socks5ServerConfig _socks5 = new();
    private HttpProxyServerConfig _http = new();
    private string _psk = "";
    private string _uPskStorePath = "";
    private string _paddingPolicy = "";
    private string _rejectPolicy = "";
    private ulong _slidingWindowFilterSize;
    private string _unsafeFallbackAddress = "";
    private string _unsafeRequestStreamPrefix = "";
    private string _unsafeResponseStreamPrefix = "";

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("protocol")]
    [CfgRequired]
    public string Protocol { get => _protocol; set => SetProperty(ref _protocol, value ?? ""); }

    [JsonPropertyName("tcpListeners")]
    public ObservableCollection<TcpListenerConfig> TcpListeners { get => _tcpListeners; set => SetProperty(ref _tcpListeners, value ?? new()); }

    [JsonPropertyName("udpListeners")]
    public ObservableCollection<UdpListenerConfig> UdpListeners { get => _udpListeners; set => SetProperty(ref _udpListeners, value ?? new()); }

    [JsonPropertyName("unixListeners")]
    public ObservableCollection<UnixListenerConfig> UnixListeners { get => _unixListeners; set => SetProperty(ref _unixListeners, value ?? new()); }

    [JsonPropertyName("mtu")]
    public int Mtu { get => _mtu; set => SetProperty(ref _mtu, value); }

    // Deprecated single-listener fields. Still accepted by shadowsocks-go (ignored when explicit listeners exist
    // unless enableTCP / enableUDP is true, in which case an implicit listener is appended).
    [JsonPropertyName("listen")]
    public string Listen { get => _listen; set => SetProperty(ref _listen, value ?? ""); }

    [JsonPropertyName("listenerFwmark")]
    public int ListenerFwmark { get => _listenerFwmark; set => SetProperty(ref _listenerFwmark, value); }

    [JsonPropertyName("listenerTrafficClass")]
    public int ListenerTrafficClass { get => _listenerTrafficClass; set => SetProperty(ref _listenerTrafficClass, value); }

    [JsonPropertyName("enableTCP")]
    public bool EnableTcp { get => _enableTcp; set => SetProperty(ref _enableTcp, value); }

    [JsonPropertyName("listenerTFO")]
    public bool ListenerTfo { get => _listenerTfo; set => SetProperty(ref _listenerTfo, value); }

    [JsonPropertyName("disableInitialPayloadWait")]
    public bool DisableInitialPayloadWait { get => _disableInitialPayloadWait; set => SetProperty(ref _disableInitialPayloadWait, value); }

    [JsonPropertyName("enableUDP")]
    public bool EnableUdp { get => _enableUdp; set => SetProperty(ref _enableUdp, value); }

    [JsonPropertyName("natTimeoutSec")]
    public int NatTimeoutSec { get => _natTimeoutSec; set => SetProperty(ref _natTimeoutSec, value); }

    [JsonPropertyName("udpBatchMode")]
    public string UdpBatchMode { get => _udpBatchMode; set => SetProperty(ref _udpBatchMode, value ?? ""); }

    [JsonPropertyName("udpRelayBatchSize")]
    public int UdpRelayBatchSize { get => _udpRelayBatchSize; set => SetProperty(ref _udpRelayBatchSize, value); }

    [JsonPropertyName("udpServerRecvBatchSize")]
    public int UdpServerRecvBatchSize { get => _udpServerRecvBatchSize; set => SetProperty(ref _udpServerRecvBatchSize, value); }

    [JsonPropertyName("udpSendChannelCapacity")]
    public int UdpSendChannelCapacity { get => _udpSendChannelCapacity; set => SetProperty(ref _udpSendChannelCapacity, value); }

    [JsonPropertyName("tunnelRemoteAddress")]
    public string TunnelRemoteAddress { get => _tunnelRemoteAddress; set => SetProperty(ref _tunnelRemoteAddress, value ?? ""); }

    [JsonPropertyName("tunnelUDPTargetOnly")]
    public bool TunnelUdpTargetOnly { get => _tunnelUdpTargetOnly; set => SetProperty(ref _tunnelUdpTargetOnly, value); }

    [JsonPropertyName("allowSegmentedFixedLengthHeader")]
    public bool AllowSegmentedFixedLengthHeader { get => _allowSegmentedFixedLengthHeader; set => SetProperty(ref _allowSegmentedFixedLengthHeader, value); }

    [JsonPropertyName("socks5")]
    public Socks5ServerConfig Socks5 { get => _socks5; set => SetProperty(ref _socks5, value ?? new()); }

    [JsonPropertyName("http")]
    public HttpProxyServerConfig Http { get => _http; set => SetProperty(ref _http, value ?? new()); }

    [JsonPropertyName("psk")]
    public string Psk { get => _psk; set => SetProperty(ref _psk, value ?? ""); }

    [JsonPropertyName("uPSKStorePath")]
    public string UPskStorePath { get => _uPskStorePath; set => SetProperty(ref _uPskStorePath, value ?? ""); }

    [JsonPropertyName("paddingPolicy")]
    public string PaddingPolicy { get => _paddingPolicy; set => SetProperty(ref _paddingPolicy, value ?? ""); }

    [JsonPropertyName("rejectPolicy")]
    public string RejectPolicy { get => _rejectPolicy; set => SetProperty(ref _rejectPolicy, value ?? ""); }

    [JsonPropertyName("slidingWindowFilterSize")]
    public ulong SlidingWindowFilterSize { get => _slidingWindowFilterSize; set => SetProperty(ref _slidingWindowFilterSize, value); }

    [JsonPropertyName("unsafeFallbackAddress")]
    public string UnsafeFallbackAddress { get => _unsafeFallbackAddress; set => SetProperty(ref _unsafeFallbackAddress, value ?? ""); }

    [JsonPropertyName("unsafeRequestStreamPrefix")]
    public string UnsafeRequestStreamPrefix { get => _unsafeRequestStreamPrefix; set => SetProperty(ref _unsafeRequestStreamPrefix, value ?? ""); }

    [JsonPropertyName("unsafeResponseStreamPrefix")]
    public string UnsafeResponseStreamPrefix { get => _unsafeResponseStreamPrefix; set => SetProperty(ref _unsafeResponseStreamPrefix, value ?? ""); }
}

public sealed class Socks5ServerConfig : CfgObject
{
    private ObservableCollection<UserInfo> _users = new();
    private bool _enableUserPassAuth;

    [JsonPropertyName("users")]
    public ObservableCollection<UserInfo> Users { get => _users; set => SetProperty(ref _users, value ?? new()); }

    [JsonPropertyName("enableUserPassAuth")]
    public bool EnableUserPassAuth { get => _enableUserPassAuth; set => SetProperty(ref _enableUserPassAuth, value); }
}

public sealed class UserInfo : CfgObject
{
    private string _username = "";
    private string _password = "";

    [JsonPropertyName("username")]
    [CfgRequired]
    public string Username { get => _username; set => SetProperty(ref _username, value ?? ""); }

    [JsonPropertyName("password")]
    [CfgRequired]
    public string Password { get => _password; set => SetProperty(ref _password, value ?? ""); }
}

public sealed class HttpProxyServerConfig : CfgObject
{
    private ObservableCollection<UserInfo> _users = new();
    private string _certList = "";
    private string _clientCas = "";
    private ObservableCollection<EncryptedClientHelloKey> _encryptedClientHelloKeys = new();
    private bool _enableBasicAuth;
    private bool _enableTls;
    private bool _requireAndVerifyClientCert;

    [JsonPropertyName("users")]
    public ObservableCollection<UserInfo> Users { get => _users; set => SetProperty(ref _users, value ?? new()); }

    [JsonPropertyName("certList")]
    public string CertList { get => _certList; set => SetProperty(ref _certList, value ?? ""); }

    [JsonPropertyName("clientCAs")]
    public string ClientCas { get => _clientCas; set => SetProperty(ref _clientCas, value ?? ""); }

    [JsonPropertyName("encryptedClientHelloKeys")]
    public ObservableCollection<EncryptedClientHelloKey> EncryptedClientHelloKeys { get => _encryptedClientHelloKeys; set => SetProperty(ref _encryptedClientHelloKeys, value ?? new()); }

    [JsonPropertyName("enableBasicAuth")]
    public bool EnableBasicAuth { get => _enableBasicAuth; set => SetProperty(ref _enableBasicAuth, value); }

    [JsonPropertyName("enableTLS")]
    public bool EnableTls { get => _enableTls; set => SetProperty(ref _enableTls, value); }

    [JsonPropertyName("requireAndVerifyClientCert")]
    public bool RequireAndVerifyClientCert { get => _requireAndVerifyClientCert; set => SetProperty(ref _requireAndVerifyClientCert, value); }
}

public sealed class EncryptedClientHelloKey : CfgObject
{
    private string _config = "";
    private string _privateKey = "";
    private bool _sendAsRetry;

    [JsonPropertyName("config")]
    [CfgRequired]
    public string Config { get => _config; set => SetProperty(ref _config, value ?? ""); }

    [JsonPropertyName("privateKey")]
    [CfgRequired]
    public string PrivateKey { get => _privateKey; set => SetProperty(ref _privateKey, value ?? ""); }

    [JsonPropertyName("sendAsRetry")]
    [CfgRequired]
    public bool SendAsRetry { get => _sendAsRetry; set => SetProperty(ref _sendAsRetry, value); }
}

public abstract class ListenerConfigBase : CfgObject
{
    private string _network;
    private string _address = "";

    protected ListenerConfigBase(string defaultNetwork = "tcp")
    {
        _network = defaultNetwork;
    }

    [JsonPropertyName("network")]
    [CfgRequired]
    public string Network { get => _network; set => SetProperty(ref _network, value ?? ""); }

    [JsonPropertyName("address")]
    [CfgRequired]
    public string Address { get => _address; set => SetProperty(ref _address, value ?? ""); }
}

public abstract class IpListenerConfigBase : ListenerConfigBase
{
    protected IpListenerConfigBase(string defaultNetwork = "tcp") : base(defaultNetwork)
    {
    }
    private int _fwmark;
    private int _trafficClass;
    private bool _reusePort;
    private string _pathMtuDiscovery = "";

    [JsonPropertyName("fwmark")]
    public int Fwmark { get => _fwmark; set => SetProperty(ref _fwmark, value); }

    [JsonPropertyName("trafficClass")]
    public int TrafficClass { get => _trafficClass; set => SetProperty(ref _trafficClass, value); }

    [JsonPropertyName("reusePort")]
    public bool ReusePort { get => _reusePort; set => SetProperty(ref _reusePort, value); }

    [JsonPropertyName("pathMTUDiscovery")]
    public string PathMtuDiscovery { get => _pathMtuDiscovery; set => SetProperty(ref _pathMtuDiscovery, value ?? ""); }
}

public sealed class TcpListenerConfig : IpListenerConfigBase
{
    private bool _fastOpen;
    private bool _fastOpenFallback;
    private bool _multipath;
    private int _fastOpenBacklog;
    private int _deferAcceptSecs;
    private int _userTimeoutMsecs;
    private bool _disableInitialPayloadWait;
    private string _initialPayloadWaitTimeout = "";
    private int _initialPayloadWaitBufferSize;

    [JsonPropertyName("fastOpen")]
    public bool FastOpen { get => _fastOpen; set => SetProperty(ref _fastOpen, value); }

    [JsonPropertyName("fastOpenFallback")]
    public bool FastOpenFallback { get => _fastOpenFallback; set => SetProperty(ref _fastOpenFallback, value); }

    [JsonPropertyName("multipath")]
    public bool Multipath { get => _multipath; set => SetProperty(ref _multipath, value); }

    [JsonPropertyName("fastOpenBacklog")]
    public int FastOpenBacklog { get => _fastOpenBacklog; set => SetProperty(ref _fastOpenBacklog, value); }

    [JsonPropertyName("deferAcceptSecs")]
    public int DeferAcceptSecs { get => _deferAcceptSecs; set => SetProperty(ref _deferAcceptSecs, value); }

    [JsonPropertyName("userTimeoutMsecs")]
    public int UserTimeoutMsecs { get => _userTimeoutMsecs; set => SetProperty(ref _userTimeoutMsecs, value); }

    [JsonPropertyName("disableInitialPayloadWait")]
    public bool DisableInitialPayloadWait { get => _disableInitialPayloadWait; set => SetProperty(ref _disableInitialPayloadWait, value); }

    [JsonPropertyName("initialPayloadWaitTimeout")]
    public string InitialPayloadWaitTimeout { get => _initialPayloadWaitTimeout; set => SetProperty(ref _initialPayloadWaitTimeout, value ?? ""); }

    [JsonPropertyName("initialPayloadWaitBufferSize")]
    public int InitialPayloadWaitBufferSize { get => _initialPayloadWaitBufferSize; set => SetProperty(ref _initialPayloadWaitBufferSize, value); }
}

public sealed class UdpListenerConfig : IpListenerConfigBase
{
    public UdpListenerConfig() : base("udp")
    {
    }

    private string _batchMode = "";
    private int _relayBatchSize;
    private int _serverRecvBatchSize;
    private int _sendChannelCapacity;
    private string _natTimeout = "";
    private bool _allowFragmentation;

    [JsonPropertyName("batchMode")]
    public string BatchMode { get => _batchMode; set => SetProperty(ref _batchMode, value ?? ""); }

    [JsonPropertyName("relayBatchSize")]
    public int RelayBatchSize { get => _relayBatchSize; set => SetProperty(ref _relayBatchSize, value); }

    [JsonPropertyName("serverRecvBatchSize")]
    public int ServerRecvBatchSize { get => _serverRecvBatchSize; set => SetProperty(ref _serverRecvBatchSize, value); }

    [JsonPropertyName("sendChannelCapacity")]
    public int SendChannelCapacity { get => _sendChannelCapacity; set => SetProperty(ref _sendChannelCapacity, value); }

    [JsonPropertyName("natTimeout")]
    public string NatTimeout { get => _natTimeout; set => SetProperty(ref _natTimeout, value ?? ""); }

    [JsonPropertyName("allowFragmentation")]
    public bool AllowFragmentation { get => _allowFragmentation; set => SetProperty(ref _allowFragmentation, value); }
}

public sealed class UnixListenerConfig : ListenerConfigBase
{
    public UnixListenerConfig() : base("unix")
    {
    }

    private string _owner = "";
    private string _group = "";
    private string _mode = "";
    private bool _disableInitialPayloadWait;
    private string _initialPayloadWaitTimeout = "";
    private int _initialPayloadWaitBufferSize;

    [JsonPropertyName("owner")]
    [JsonConverter(typeof(IntOrStringJsonConverter))]
    public string Owner { get => _owner; set => SetProperty(ref _owner, value ?? ""); }

    [JsonPropertyName("group")]
    [JsonConverter(typeof(IntOrStringJsonConverter))]
    public string Group { get => _group; set => SetProperty(ref _group, value ?? ""); }

    [JsonPropertyName("mode")]
    public string Mode { get => _mode; set => SetProperty(ref _mode, value ?? ""); }

    [JsonPropertyName("disableInitialPayloadWait")]
    public bool DisableInitialPayloadWait { get => _disableInitialPayloadWait; set => SetProperty(ref _disableInitialPayloadWait, value); }

    [JsonPropertyName("initialPayloadWaitTimeout")]
    public string InitialPayloadWaitTimeout { get => _initialPayloadWaitTimeout; set => SetProperty(ref _initialPayloadWaitTimeout, value ?? ""); }

    [JsonPropertyName("initialPayloadWaitBufferSize")]
    public int InitialPayloadWaitBufferSize { get => _initialPayloadWaitBufferSize; set => SetProperty(ref _initialPayloadWaitBufferSize, value); }
}

// ---------------------------------------------------------------------------
// Clients
// ---------------------------------------------------------------------------

public sealed class ClientConfig : CfgObject
{
    private string _name = "";
    private string _protocol = "2022-blake3-aes-128-gcm";
    private string _network = "";
    private string _endpoint = "";
    private string _tcpAddress = "";
    private string _udpAddress = "";
    private string _overrideResolverDialAddress = "";
    private int _dialerFwmark;
    private int _dialerTrafficClass;
    private bool _enableTcp;
    private string _tcpPathMtuDiscovery = "";
    private bool _dialerTfo;
    private bool _tcpFastOpenFallback;
    private bool _multipathTcp;
    private bool _allowSegmentedFixedLengthHeader;
    private bool _enableUdp;
    private string _udpPathMtuDiscovery = "";
    private bool _allowFragmentation;
    private int _mtu = 1492;
    private Socks5ClientConfig _socks5 = new();
    private HttpProxyClientConfig _http = new();
    private string _psk = "";
    private ObservableCollection<string> _iPsks = new();
    private string _paddingPolicy = "";
    private ulong _slidingWindowFilterSize;
    private string _unsafeRequestStreamPrefix = "";
    private string _unsafeResponseStreamPrefix = "";

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("protocol")]
    [CfgRequired]
    public string Protocol { get => _protocol; set => SetProperty(ref _protocol, value ?? ""); }

    [JsonPropertyName("network")]
    public string Network { get => _network; set => SetProperty(ref _network, value ?? ""); }

    [JsonPropertyName("endpoint")]
    public string Endpoint { get => _endpoint; set => SetProperty(ref _endpoint, value ?? ""); }

    [JsonPropertyName("tcpAddress")]
    public string TcpAddress { get => _tcpAddress; set => SetProperty(ref _tcpAddress, value ?? ""); }

    [JsonPropertyName("udpAddress")]
    public string UdpAddress { get => _udpAddress; set => SetProperty(ref _udpAddress, value ?? ""); }

    [JsonPropertyName("overrideResolverDialAddress")]
    public string OverrideResolverDialAddress { get => _overrideResolverDialAddress; set => SetProperty(ref _overrideResolverDialAddress, value ?? ""); }

    [JsonPropertyName("dialerFwmark")]
    public int DialerFwmark { get => _dialerFwmark; set => SetProperty(ref _dialerFwmark, value); }

    [JsonPropertyName("dialerTrafficClass")]
    public int DialerTrafficClass { get => _dialerTrafficClass; set => SetProperty(ref _dialerTrafficClass, value); }

    [JsonPropertyName("enableTCP")]
    public bool EnableTcp { get => _enableTcp; set => SetProperty(ref _enableTcp, value); }

    [JsonPropertyName("tcpPathMTUDiscovery")]
    public string TcpPathMtuDiscovery { get => _tcpPathMtuDiscovery; set => SetProperty(ref _tcpPathMtuDiscovery, value ?? ""); }

    [JsonPropertyName("dialerTFO")]
    public bool DialerTfo { get => _dialerTfo; set => SetProperty(ref _dialerTfo, value); }

    [JsonPropertyName("tcpFastOpenFallback")]
    public bool TcpFastOpenFallback { get => _tcpFastOpenFallback; set => SetProperty(ref _tcpFastOpenFallback, value); }

    [JsonPropertyName("multipathTCP")]
    public bool MultipathTcp { get => _multipathTcp; set => SetProperty(ref _multipathTcp, value); }

    [JsonPropertyName("allowSegmentedFixedLengthHeader")]
    public bool AllowSegmentedFixedLengthHeader { get => _allowSegmentedFixedLengthHeader; set => SetProperty(ref _allowSegmentedFixedLengthHeader, value); }

    [JsonPropertyName("enableUDP")]
    public bool EnableUdp { get => _enableUdp; set => SetProperty(ref _enableUdp, value); }

    [JsonPropertyName("udpPathMTUDiscovery")]
    public string UdpPathMtuDiscovery { get => _udpPathMtuDiscovery; set => SetProperty(ref _udpPathMtuDiscovery, value ?? ""); }

    [JsonPropertyName("allowFragmentation")]
    public bool AllowFragmentation { get => _allowFragmentation; set => SetProperty(ref _allowFragmentation, value); }

    [JsonPropertyName("mtu")]
    public int Mtu { get => _mtu; set => SetProperty(ref _mtu, value); }

    [JsonPropertyName("socks5")]
    public Socks5ClientConfig Socks5 { get => _socks5; set => SetProperty(ref _socks5, value ?? new()); }

    [JsonPropertyName("http")]
    public HttpProxyClientConfig Http { get => _http; set => SetProperty(ref _http, value ?? new()); }

    [JsonPropertyName("psk")]
    public string Psk { get => _psk; set => SetProperty(ref _psk, value ?? ""); }

    [JsonPropertyName("iPSKs")]
    public ObservableCollection<string> IPsks { get => _iPsks; set => SetProperty(ref _iPsks, value ?? new()); }

    [JsonPropertyName("paddingPolicy")]
    public string PaddingPolicy { get => _paddingPolicy; set => SetProperty(ref _paddingPolicy, value ?? ""); }

    [JsonPropertyName("slidingWindowFilterSize")]
    public ulong SlidingWindowFilterSize { get => _slidingWindowFilterSize; set => SetProperty(ref _slidingWindowFilterSize, value); }

    [JsonPropertyName("unsafeRequestStreamPrefix")]
    public string UnsafeRequestStreamPrefix { get => _unsafeRequestStreamPrefix; set => SetProperty(ref _unsafeRequestStreamPrefix, value ?? ""); }

    [JsonPropertyName("unsafeResponseStreamPrefix")]
    public string UnsafeResponseStreamPrefix { get => _unsafeResponseStreamPrefix; set => SetProperty(ref _unsafeResponseStreamPrefix, value ?? ""); }
}

public sealed class Socks5ClientConfig : CfgObject
{
    private string _username = "";
    private string _password = "";
    private bool _enableUserPassAuth;

    [JsonPropertyName("username")]
    public string Username { get => _username; set => SetProperty(ref _username, value ?? ""); }

    [JsonPropertyName("password")]
    public string Password { get => _password; set => SetProperty(ref _password, value ?? ""); }

    [JsonPropertyName("enableUserPassAuth")]
    public bool EnableUserPassAuth { get => _enableUserPassAuth; set => SetProperty(ref _enableUserPassAuth, value); }
}

public sealed class HttpProxyClientConfig : CfgObject
{
    private string _certList = "";
    private string _rootCas = "";
    private string _serverName = "";
    private string _echConfigList = "";
    private string _username = "";
    private string _password = "";
    private bool _useTls;
    private bool _useBasicAuth;

    [JsonPropertyName("certList")]
    public string CertList { get => _certList; set => SetProperty(ref _certList, value ?? ""); }

    [JsonPropertyName("rootCAs")]
    public string RootCas { get => _rootCas; set => SetProperty(ref _rootCas, value ?? ""); }

    [JsonPropertyName("serverName")]
    public string ServerName { get => _serverName; set => SetProperty(ref _serverName, value ?? ""); }

    [JsonPropertyName("echConfigList")]
    public string EchConfigList { get => _echConfigList; set => SetProperty(ref _echConfigList, value ?? ""); }

    [JsonPropertyName("username")]
    public string Username { get => _username; set => SetProperty(ref _username, value ?? ""); }

    [JsonPropertyName("password")]
    public string Password { get => _password; set => SetProperty(ref _password, value ?? ""); }

    [JsonPropertyName("useTLS")]
    public bool UseTls { get => _useTls; set => SetProperty(ref _useTls, value); }

    [JsonPropertyName("useBasicAuth")]
    public bool UseBasicAuth { get => _useBasicAuth; set => SetProperty(ref _useBasicAuth, value); }
}

// ---------------------------------------------------------------------------
// Client groups
// ---------------------------------------------------------------------------

public sealed class ClientGroupConfig : CfgObject
{
    private string _name = "";
    private TcpClientSelection _tcp = new();
    private UdpClientSelection _udp = new();

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("tcp")]
    public TcpClientSelection Tcp { get => _tcp; set => SetProperty(ref _tcp, value ?? new()); }

    [JsonPropertyName("udp")]
    public UdpClientSelection Udp { get => _udp; set => SetProperty(ref _udp, value ?? new()); }
}

public sealed class TcpClientSelection : CfgObject
{
    private string _policy = "round-robin";
    private ObservableCollection<string> _clients = new();
    private TcpProbeConfig _probe = new();

    [JsonPropertyName("policy")]
    [CfgRequired]
    public string Policy { get => _policy; set => SetProperty(ref _policy, value ?? ""); }

    [JsonPropertyName("clients")]
    [CfgRequired]
    public ObservableCollection<string> Clients { get => _clients; set => SetProperty(ref _clients, value ?? new()); }

    [JsonPropertyName("probe")]
    public TcpProbeConfig Probe { get => _probe; set => SetProperty(ref _probe, value ?? new()); }
}

public sealed class UdpClientSelection : CfgObject
{
    private string _policy = "round-robin";
    private ObservableCollection<string> _clients = new();
    private UdpProbeConfig _probe = new();

    [JsonPropertyName("policy")]
    [CfgRequired]
    public string Policy { get => _policy; set => SetProperty(ref _policy, value ?? ""); }

    [JsonPropertyName("clients")]
    [CfgRequired]
    public ObservableCollection<string> Clients { get => _clients; set => SetProperty(ref _clients, value ?? new()); }

    [JsonPropertyName("probe")]
    public UdpProbeConfig Probe { get => _probe; set => SetProperty(ref _probe, value ?? new()); }
}

public sealed class TcpProbeConfig : CfgObject
{
    private string _timeout = "";
    private string _interval = "";
    private int _concurrency;
    private string _address = "";
    private string _escapedPath = "";
    private string _host = "";

    [JsonPropertyName("timeout")]
    public string Timeout { get => _timeout; set => SetProperty(ref _timeout, value ?? ""); }

    [JsonPropertyName("interval")]
    public string Interval { get => _interval; set => SetProperty(ref _interval, value ?? ""); }

    [JsonPropertyName("concurrency")]
    public int Concurrency { get => _concurrency; set => SetProperty(ref _concurrency, value); }

    [JsonPropertyName("address")]
    public string Address { get => _address; set => SetProperty(ref _address, value ?? ""); }

    [JsonPropertyName("escapedPath")]
    public string EscapedPath { get => _escapedPath; set => SetProperty(ref _escapedPath, value ?? ""); }

    [JsonPropertyName("host")]
    public string Host { get => _host; set => SetProperty(ref _host, value ?? ""); }
}

public sealed class UdpProbeConfig : CfgObject
{
    private string _timeout = "";
    private string _interval = "";
    private int _concurrency;
    private string _address = "";

    [JsonPropertyName("timeout")]
    public string Timeout { get => _timeout; set => SetProperty(ref _timeout, value ?? ""); }

    [JsonPropertyName("interval")]
    public string Interval { get => _interval; set => SetProperty(ref _interval, value ?? ""); }

    [JsonPropertyName("concurrency")]
    public int Concurrency { get => _concurrency; set => SetProperty(ref _concurrency, value); }

    [JsonPropertyName("address")]
    public string Address { get => _address; set => SetProperty(ref _address, value ?? ""); }
}

// ---------------------------------------------------------------------------
// DNS
// ---------------------------------------------------------------------------

public sealed class ResolverConfig : CfgObject
{
    private string _name = "";
    private string _type = "";
    private string _addrPort = "";
    private string _tcpClientName = "";
    private string _udpClientName = "";
    private int _cacheSize;

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("type")]
    public string Type { get => _type; set => SetProperty(ref _type, value ?? ""); }

    [JsonPropertyName("addrPort")]
    public string AddrPort { get => _addrPort; set => SetProperty(ref _addrPort, value ?? ""); }

    [JsonPropertyName("tcpClientName")]
    public string TcpClientName { get => _tcpClientName; set => SetProperty(ref _tcpClientName, value ?? ""); }

    [JsonPropertyName("udpClientName")]
    public string UdpClientName { get => _udpClientName; set => SetProperty(ref _udpClientName, value ?? ""); }

    [JsonPropertyName("cacheSize")]
    public int CacheSize { get => _cacheSize; set => SetProperty(ref _cacheSize, value); }
}

// ---------------------------------------------------------------------------
// Router
// ---------------------------------------------------------------------------

public sealed class RouterConfig : CfgObject
{
    private string _defaultTcpClientName = "";
    private string _defaultUdpClientName = "";
    private string _geoLite2CountryDbPath = "";
    private ObservableCollection<DomainSetConfig> _domainSets = new();
    private ObservableCollection<PrefixSetConfig> _prefixSets = new();
    private ObservableCollection<RouteConfig> _routes = new();

    [JsonPropertyName("defaultTCPClientName")]
    public string DefaultTcpClientName { get => _defaultTcpClientName; set => SetProperty(ref _defaultTcpClientName, value ?? ""); }

    [JsonPropertyName("defaultUDPClientName")]
    public string DefaultUdpClientName { get => _defaultUdpClientName; set => SetProperty(ref _defaultUdpClientName, value ?? ""); }

    [JsonPropertyName("geoLite2CountryDbPath")]
    public string GeoLite2CountryDbPath { get => _geoLite2CountryDbPath; set => SetProperty(ref _geoLite2CountryDbPath, value ?? ""); }

    [JsonPropertyName("domainSets")]
    public ObservableCollection<DomainSetConfig> DomainSets { get => _domainSets; set => SetProperty(ref _domainSets, value ?? new()); }

    [JsonPropertyName("prefixSets")]
    public ObservableCollection<PrefixSetConfig> PrefixSets { get => _prefixSets; set => SetProperty(ref _prefixSets, value ?? new()); }

    [JsonPropertyName("routes")]
    public ObservableCollection<RouteConfig> Routes { get => _routes; set => SetProperty(ref _routes, value ?? new()); }
}

public sealed class DomainSetConfig : CfgObject
{
    private string _name = "";
    private string _type = "";
    private string _path = "";

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("type")]
    public string Type { get => _type; set => SetProperty(ref _type, value ?? ""); }

    [JsonPropertyName("path")]
    [CfgRequired]
    public string Path { get => _path; set => SetProperty(ref _path, value ?? ""); }
}

public sealed class PrefixSetConfig : CfgObject
{
    private string _name = "";
    private string _path = "";

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("path")]
    [CfgRequired]
    public string Path { get => _path; set => SetProperty(ref _path, value ?? ""); }
}

public sealed class RouteConfig : CfgObject
{
    private string _name = "";
    private string _network = "";
    private string _client = "";
    private string _resolver = "";
    private ObservableCollection<string> _fromServers = new();
    private ObservableCollection<string> _fromUsers = new();
    private ObservableCollection<int> _fromPorts = new();
    private string _fromPortRanges = "";
    private ObservableCollection<string> _fromPrefixes = new();
    private ObservableCollection<string> _fromPrefixSets = new();
    private ObservableCollection<string> _fromGeoIpCountries = new();
    private ObservableCollection<int> _toPorts = new();
    private string _toPortRanges = "";
    private ObservableCollection<string> _toDomains = new();
    private ObservableCollection<string> _toDomainSets = new();
    private ObservableCollection<string> _toMatchedDomainExpectedPrefixes = new();
    private ObservableCollection<string> _toMatchedDomainExpectedPrefixSets = new();
    private ObservableCollection<string> _toMatchedDomainExpectedGeoIpCountries = new();
    private ObservableCollection<string> _toPrefixes = new();
    private ObservableCollection<string> _toPrefixSets = new();
    private ObservableCollection<string> _toGeoIpCountries = new();
    private bool _disableNameResolutionForIpRules;
    private bool _invertFromServers;
    private bool _invertFromUsers;
    private bool _invertFromPrefixes;
    private bool _invertFromGeoIpCountries;
    private bool _invertFromPorts;
    private bool _invertToDomains;
    private bool _invertToMatchedDomainExpectedPrefixes;
    private bool _invertToMatchedDomainExpectedGeoIpCountries;
    private bool _invertToPrefixes;
    private bool _invertToGeoIpCountries;
    private bool _invertToPorts;

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("network")]
    public string Network { get => _network; set => SetProperty(ref _network, value ?? ""); }

    [JsonPropertyName("client")]
    [CfgRequired]
    public string Client { get => _client; set => SetProperty(ref _client, value ?? ""); }

    [JsonPropertyName("resolver")]
    public string Resolver { get => _resolver; set => SetProperty(ref _resolver, value ?? ""); }

    [JsonPropertyName("fromServers")]
    public ObservableCollection<string> FromServers { get => _fromServers; set => SetProperty(ref _fromServers, value ?? new()); }

    [JsonPropertyName("fromUsers")]
    public ObservableCollection<string> FromUsers { get => _fromUsers; set => SetProperty(ref _fromUsers, value ?? new()); }

    [JsonPropertyName("fromPorts")]
    public ObservableCollection<int> FromPorts { get => _fromPorts; set => SetProperty(ref _fromPorts, value ?? new()); }

    [JsonPropertyName("fromPortRanges")]
    public string FromPortRanges { get => _fromPortRanges; set => SetProperty(ref _fromPortRanges, value ?? ""); }

    [JsonPropertyName("fromPrefixes")]
    public ObservableCollection<string> FromPrefixes { get => _fromPrefixes; set => SetProperty(ref _fromPrefixes, value ?? new()); }

    [JsonPropertyName("fromPrefixSets")]
    public ObservableCollection<string> FromPrefixSets { get => _fromPrefixSets; set => SetProperty(ref _fromPrefixSets, value ?? new()); }

    [JsonPropertyName("fromGeoIPCountries")]
    public ObservableCollection<string> FromGeoIpCountries { get => _fromGeoIpCountries; set => SetProperty(ref _fromGeoIpCountries, value ?? new()); }

    [JsonPropertyName("toPorts")]
    public ObservableCollection<int> ToPorts { get => _toPorts; set => SetProperty(ref _toPorts, value ?? new()); }

    [JsonPropertyName("toPortRanges")]
    public string ToPortRanges { get => _toPortRanges; set => SetProperty(ref _toPortRanges, value ?? ""); }

    [JsonPropertyName("toDomains")]
    public ObservableCollection<string> ToDomains { get => _toDomains; set => SetProperty(ref _toDomains, value ?? new()); }

    [JsonPropertyName("toDomainSets")]
    public ObservableCollection<string> ToDomainSets { get => _toDomainSets; set => SetProperty(ref _toDomainSets, value ?? new()); }

    [JsonPropertyName("toMatchedDomainExpectedPrefixes")]
    public ObservableCollection<string> ToMatchedDomainExpectedPrefixes { get => _toMatchedDomainExpectedPrefixes; set => SetProperty(ref _toMatchedDomainExpectedPrefixes, value ?? new()); }

    [JsonPropertyName("toMatchedDomainExpectedPrefixSets")]
    public ObservableCollection<string> ToMatchedDomainExpectedPrefixSets { get => _toMatchedDomainExpectedPrefixSets; set => SetProperty(ref _toMatchedDomainExpectedPrefixSets, value ?? new()); }

    [JsonPropertyName("toMatchedDomainExpectedGeoIPCountries")]
    public ObservableCollection<string> ToMatchedDomainExpectedGeoIpCountries { get => _toMatchedDomainExpectedGeoIpCountries; set => SetProperty(ref _toMatchedDomainExpectedGeoIpCountries, value ?? new()); }

    [JsonPropertyName("toPrefixes")]
    public ObservableCollection<string> ToPrefixes { get => _toPrefixes; set => SetProperty(ref _toPrefixes, value ?? new()); }

    [JsonPropertyName("toPrefixSets")]
    public ObservableCollection<string> ToPrefixSets { get => _toPrefixSets; set => SetProperty(ref _toPrefixSets, value ?? new()); }

    [JsonPropertyName("toGeoIPCountries")]
    public ObservableCollection<string> ToGeoIpCountries { get => _toGeoIpCountries; set => SetProperty(ref _toGeoIpCountries, value ?? new()); }

    [JsonPropertyName("disableNameResolutionForIPRules")]
    public bool DisableNameResolutionForIpRules { get => _disableNameResolutionForIpRules; set => SetProperty(ref _disableNameResolutionForIpRules, value); }

    [JsonPropertyName("invertFromServers")]
    public bool InvertFromServers { get => _invertFromServers; set => SetProperty(ref _invertFromServers, value); }

    [JsonPropertyName("invertFromUsers")]
    public bool InvertFromUsers { get => _invertFromUsers; set => SetProperty(ref _invertFromUsers, value); }

    [JsonPropertyName("invertFromPrefixes")]
    public bool InvertFromPrefixes { get => _invertFromPrefixes; set => SetProperty(ref _invertFromPrefixes, value); }

    [JsonPropertyName("invertFromGeoIPCountries")]
    public bool InvertFromGeoIpCountries { get => _invertFromGeoIpCountries; set => SetProperty(ref _invertFromGeoIpCountries, value); }

    [JsonPropertyName("invertFromPorts")]
    public bool InvertFromPorts { get => _invertFromPorts; set => SetProperty(ref _invertFromPorts, value); }

    [JsonPropertyName("invertToDomains")]
    public bool InvertToDomains { get => _invertToDomains; set => SetProperty(ref _invertToDomains, value); }

    [JsonPropertyName("invertToMatchedDomainExpectedPrefixes")]
    public bool InvertToMatchedDomainExpectedPrefixes { get => _invertToMatchedDomainExpectedPrefixes; set => SetProperty(ref _invertToMatchedDomainExpectedPrefixes, value); }

    [JsonPropertyName("invertToMatchedDomainExpectedGeoIPCountries")]
    public bool InvertToMatchedDomainExpectedGeoIpCountries { get => _invertToMatchedDomainExpectedGeoIpCountries; set => SetProperty(ref _invertToMatchedDomainExpectedGeoIpCountries, value); }

    [JsonPropertyName("invertToPrefixes")]
    public bool InvertToPrefixes { get => _invertToPrefixes; set => SetProperty(ref _invertToPrefixes, value); }

    [JsonPropertyName("invertToGeoIPCountries")]
    public bool InvertToGeoIpCountries { get => _invertToGeoIpCountries; set => SetProperty(ref _invertToGeoIpCountries, value); }

    [JsonPropertyName("invertToPorts")]
    public bool InvertToPorts { get => _invertToPorts; set => SetProperty(ref _invertToPorts, value); }
}

// ---------------------------------------------------------------------------
// REST API
// ---------------------------------------------------------------------------

public sealed class ApiConfig : CfgObject
{
    private bool _enabled;
    private bool _debugPprof;
    private ObservableCollection<string> _trustedProxies = new();
    private string _realIpHeaderKey = "";
    private string _staticPath = "";
    private string _secretPath = "";
    private ObservableCollection<ApiListenerConfig> _listeners = new();

    [JsonPropertyName("enabled")]
    [CfgRequired]
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

    [JsonPropertyName("debugPprof")]
    public bool DebugPprof { get => _debugPprof; set => SetProperty(ref _debugPprof, value); }

    [JsonPropertyName("trustedProxies")]
    public ObservableCollection<string> TrustedProxies { get => _trustedProxies; set => SetProperty(ref _trustedProxies, value ?? new()); }

    [JsonPropertyName("realIPHeaderKey")]
    public string RealIpHeaderKey { get => _realIpHeaderKey; set => SetProperty(ref _realIpHeaderKey, value ?? ""); }

    [JsonPropertyName("staticPath")]
    public string StaticPath { get => _staticPath; set => SetProperty(ref _staticPath, value ?? ""); }

    [JsonPropertyName("secretPath")]
    public string SecretPath { get => _secretPath; set => SetProperty(ref _secretPath, value ?? ""); }

    [JsonPropertyName("listeners")]
    [CfgRequired]
    public ObservableCollection<ApiListenerConfig> Listeners { get => _listeners; set => SetProperty(ref _listeners, value ?? new()); }
}

public sealed class ApiListenerConfig : CfgObject
{
    private string _network = "tcp";
    private string _address = "127.0.0.1:8081";
    private int _fwmark;
    private int _trafficClass;
    private int _fastOpenBacklog;
    private int _deferAcceptSecs;
    private int _userTimeoutMsecs;
    private string _certList = "";
    private string _clientCas = "";
    private ObservableCollection<EncryptedClientHelloKey> _encryptedClientHelloKeys = new();
    private bool _enableTls;
    private bool _requireAndVerifyClientCert;
    private bool _reusePort;
    private bool _fastOpen;
    private bool _fastOpenFallback;
    private bool _multipath;

    [JsonPropertyName("network")]
    [CfgRequired]
    public string Network { get => _network; set => SetProperty(ref _network, value ?? ""); }

    [JsonPropertyName("address")]
    [CfgRequired]
    public string Address { get => _address; set => SetProperty(ref _address, value ?? ""); }

    [JsonPropertyName("fwmark")]
    public int Fwmark { get => _fwmark; set => SetProperty(ref _fwmark, value); }

    [JsonPropertyName("trafficClass")]
    public int TrafficClass { get => _trafficClass; set => SetProperty(ref _trafficClass, value); }

    [JsonPropertyName("fastOpenBacklog")]
    public int FastOpenBacklog { get => _fastOpenBacklog; set => SetProperty(ref _fastOpenBacklog, value); }

    [JsonPropertyName("deferAcceptSecs")]
    public int DeferAcceptSecs { get => _deferAcceptSecs; set => SetProperty(ref _deferAcceptSecs, value); }

    [JsonPropertyName("userTimeoutMsecs")]
    public int UserTimeoutMsecs { get => _userTimeoutMsecs; set => SetProperty(ref _userTimeoutMsecs, value); }

    [JsonPropertyName("certList")]
    public string CertList { get => _certList; set => SetProperty(ref _certList, value ?? ""); }

    [JsonPropertyName("clientCAs")]
    public string ClientCas { get => _clientCas; set => SetProperty(ref _clientCas, value ?? ""); }

    [JsonPropertyName("encryptedClientHelloKeys")]
    public ObservableCollection<EncryptedClientHelloKey> EncryptedClientHelloKeys { get => _encryptedClientHelloKeys; set => SetProperty(ref _encryptedClientHelloKeys, value ?? new()); }

    [JsonPropertyName("enableTLS")]
    public bool EnableTls { get => _enableTls; set => SetProperty(ref _enableTls, value); }

    [JsonPropertyName("requireAndVerifyClientCert")]
    public bool RequireAndVerifyClientCert { get => _requireAndVerifyClientCert; set => SetProperty(ref _requireAndVerifyClientCert, value); }

    [JsonPropertyName("reusePort")]
    public bool ReusePort { get => _reusePort; set => SetProperty(ref _reusePort, value); }

    [JsonPropertyName("fastOpen")]
    public bool FastOpen { get => _fastOpen; set => SetProperty(ref _fastOpen, value); }

    [JsonPropertyName("fastOpenFallback")]
    public bool FastOpenFallback { get => _fastOpenFallback; set => SetProperty(ref _fastOpenFallback, value); }

    [JsonPropertyName("multipath")]
    public bool Multipath { get => _multipath; set => SetProperty(ref _multipath, value); }
}

// ---------------------------------------------------------------------------
// TLS certificates
// ---------------------------------------------------------------------------

public sealed class CertStoreConfig : CfgObject
{
    private ObservableCollection<CertListConfig> _certLists = new();
    private ObservableCollection<X509PoolConfig> _x509CertPools = new();

    [JsonPropertyName("certLists")]
    public ObservableCollection<CertListConfig> CertLists { get => _certLists; set => SetProperty(ref _certLists, value ?? new()); }

    [JsonPropertyName("x509CertPools")]
    public ObservableCollection<X509PoolConfig> X509CertPools { get => _x509CertPools; set => SetProperty(ref _x509CertPools, value ?? new()); }
}

public sealed class CertListConfig : CfgObject
{
    private string _name = "";
    private ObservableCollection<CertConfig> _certs = new();
    private bool _reloadable;

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("certs")]
    [CfgRequired]
    public ObservableCollection<CertConfig> Certs { get => _certs; set => SetProperty(ref _certs, value ?? new()); }

    [JsonPropertyName("reloadable")]
    public bool Reloadable { get => _reloadable; set => SetProperty(ref _reloadable, value); }
}

public sealed class CertConfig : CfgObject
{
    private string _certPath = "";
    private string _keyPath = "";

    [JsonPropertyName("certPath")]
    [CfgRequired]
    public string CertPath { get => _certPath; set => SetProperty(ref _certPath, value ?? ""); }

    [JsonPropertyName("keyPath")]
    [CfgRequired]
    public string KeyPath { get => _keyPath; set => SetProperty(ref _keyPath, value ?? ""); }
}

public sealed class X509PoolConfig : CfgObject
{
    private string _name = "";
    private ObservableCollection<string> _certPaths = new();

    [JsonPropertyName("name")]
    [CfgRequired]
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }

    [JsonPropertyName("certPaths")]
    [CfgRequired]
    public ObservableCollection<string> CertPaths { get => _certPaths; set => SetProperty(ref _certPaths, value ?? new()); }
}
