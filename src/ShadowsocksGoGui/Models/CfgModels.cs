using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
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

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}

/// <summary>Base class for every object that maps to a shadowsocks-go JSON object.</summary>
public abstract class CfgObject : INotifyPropertyChanged
{
    [ThreadStatic]
    private static int _suppressAnyChangedDepth;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised whenever any config object property changes (used for live validation and pickers).</summary>
    public static event EventHandler? AnyChanged;

    internal static SuppressScope SuppressAnyChanged()
    {
        _suppressAnyChangedDepth++;
        return new SuppressScope(active: true);
    }

    internal struct SuppressScope : IDisposable
    {
        private bool _active;

        internal SuppressScope(bool active) => _active = active;

        public void Dispose()
        {
            if (!_active)
                return;
            _active = false;
            _suppressAnyChangedDepth--;
        }
    }

    /// <summary>Preserves JSON members that are unknown to the editor so saving never loses data.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
            return false;
        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected virtual void OnPropertyChanged(string? propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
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
    [JsonPropertyName("servers")]
    public ObservableCollection<ServerConfig> Servers { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("clients")]
    public ObservableCollection<ClientConfig> Clients { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("clientGroups")]
    public ObservableCollection<ClientGroupConfig> ClientGroups { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("dns")]
    public ObservableCollection<ResolverConfig> Dns { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("router")]
    public RouterConfig Router { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("stats")]
    public StatsConfig Stats { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("api")]
    public ApiConfig Api { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("certs")]
    public CertStoreConfig Certs { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    /// <summary>True when <paramref name="target"/> is this configuration object or any object it owns.</summary>
    public bool Contains(object? target) => CfgMetadata.ContainsObject(this, target);
}

/// <summary>Obsolete global stats switch (kept for compatibility; use <c>api.enabled</c> instead).</summary>
public sealed class StatsConfig : CfgObject
{
    [JsonPropertyName("enabled"), CfgRequired]
    public bool Enabled { get => field; set => SetProperty(ref field, value); }
}

// ---------------------------------------------------------------------------
// Servers and listeners
// ---------------------------------------------------------------------------

public sealed class ServerConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("protocol"), CfgRequired]
    public string Protocol { get => field; set => SetProperty(ref field, value ?? ""); } = "2022-blake3-aes-128-gcm";

    [JsonPropertyName("tcpListeners")]
    public ObservableCollection<TcpListenerConfig> TcpListeners { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("udpListeners")]
    public ObservableCollection<UdpListenerConfig> UdpListeners { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("unixListeners")]
    public ObservableCollection<UnixListenerConfig> UnixListeners { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("mtu")]
    public int Mtu { get => field; set => SetProperty(ref field, value); } = 1492;

    // Deprecated single-listener fields. Still accepted by shadowsocks-go (ignored when explicit listeners exist
    // unless enableTCP / enableUDP is true, in which case an implicit listener is appended).
    [JsonPropertyName("listen")]
    public string Listen { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("listenerFwmark")]
    public int ListenerFwmark { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("listenerTrafficClass")]
    public int ListenerTrafficClass { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("enableTCP")]
    public bool EnableTcp { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("listenerTFO")]
    public bool ListenerTfo { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("disableInitialPayloadWait")]
    public bool DisableInitialPayloadWait { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("enableUDP")]
    public bool EnableUdp { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("natTimeoutSec")]
    public int NatTimeoutSec { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("udpBatchMode")]
    public string UdpBatchMode { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("udpRelayBatchSize")]
    public int UdpRelayBatchSize { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("udpServerRecvBatchSize")]
    public int UdpServerRecvBatchSize { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("udpSendChannelCapacity")]
    public int UdpSendChannelCapacity { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("tunnelRemoteAddress")]
    public string TunnelRemoteAddress { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("tunnelUDPTargetOnly")]
    public bool TunnelUdpTargetOnly { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("allowSegmentedFixedLengthHeader")]
    public bool AllowSegmentedFixedLengthHeader { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("socks5")]
    public Socks5ServerConfig Socks5 { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("http")]
    public HttpProxyServerConfig Http { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("psk")]
    public string Psk { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("uPSKStorePath")]
    public string UPskStorePath { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("paddingPolicy")]
    public string PaddingPolicy { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("rejectPolicy")]
    public string RejectPolicy { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("slidingWindowFilterSize")]
    public ulong SlidingWindowFilterSize { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("unsafeFallbackAddress")]
    public string UnsafeFallbackAddress { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("unsafeRequestStreamPrefix")]
    public string UnsafeRequestStreamPrefix { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("unsafeResponseStreamPrefix")]
    public string UnsafeResponseStreamPrefix { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class Socks5ServerConfig : CfgObject
{
    [JsonPropertyName("users")]
    public ObservableCollection<UserInfo> Users { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("enableUserPassAuth")]
    public bool EnableUserPassAuth { get => field; set => SetProperty(ref field, value); }
}

public sealed class UserInfo : CfgObject
{
    [JsonPropertyName("username"), CfgRequired]
    public string Username { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("password"), CfgRequired]
    public string Password { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class HttpProxyServerConfig : CfgObject
{
    [JsonPropertyName("users")]
    public ObservableCollection<UserInfo> Users { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("certList")]
    public string CertList { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("clientCAs")]
    public string ClientCas { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("encryptedClientHelloKeys")]
    public ObservableCollection<EncryptedClientHelloKey> EncryptedClientHelloKeys { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("enableBasicAuth")]
    public bool EnableBasicAuth { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("enableTLS")]
    public bool EnableTls { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("requireAndVerifyClientCert")]
    public bool RequireAndVerifyClientCert { get => field; set => SetProperty(ref field, value); }
}

public sealed class EncryptedClientHelloKey : CfgObject
{
    [JsonPropertyName("config"), CfgRequired]
    public string Config { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("privateKey"), CfgRequired]
    public string PrivateKey { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("sendAsRetry"), CfgRequired]
    public bool SendAsRetry { get => field; set => SetProperty(ref field, value); }
}

public abstract class ListenerConfigBase : CfgObject
{
    protected ListenerConfigBase(string defaultNetwork = "tcp")
    {
        Network = defaultNetwork;
    }

    [JsonPropertyName("network"), CfgRequired]
    public string Network { get => field; set => SetProperty(ref field, value ?? ""); } = "tcp";

    [JsonPropertyName("address"), CfgRequired]
    public string Address { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public abstract class IpListenerConfigBase : ListenerConfigBase
{
    protected IpListenerConfigBase(string defaultNetwork = "tcp") : base(defaultNetwork)
    {
    }

    [JsonPropertyName("fwmark")]
    public int Fwmark { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("trafficClass")]
    public int TrafficClass { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("reusePort")]
    public bool ReusePort { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("pathMTUDiscovery")]
    public string PathMtuDiscovery { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class TcpListenerConfig : IpListenerConfigBase
{
    [JsonPropertyName("fastOpen")]
    public bool FastOpen { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("fastOpenFallback")]
    public bool FastOpenFallback { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("multipath")]
    public bool Multipath { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("fastOpenBacklog")]
    public int FastOpenBacklog { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("deferAcceptSecs")]
    public int DeferAcceptSecs { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("userTimeoutMsecs")]
    public int UserTimeoutMsecs { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("disableInitialPayloadWait")]
    public bool DisableInitialPayloadWait { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("initialPayloadWaitTimeout")]
    public string InitialPayloadWaitTimeout { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("initialPayloadWaitBufferSize")]
    public int InitialPayloadWaitBufferSize { get => field; set => SetProperty(ref field, value); }
}

public sealed class UdpListenerConfig : IpListenerConfigBase
{
    public UdpListenerConfig() : base("udp")
    {
    }

    [JsonPropertyName("batchMode")]
    public string BatchMode { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("relayBatchSize")]
    public int RelayBatchSize { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("serverRecvBatchSize")]
    public int ServerRecvBatchSize { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("sendChannelCapacity")]
    public int SendChannelCapacity { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("natTimeout")]
    public string NatTimeout { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("allowFragmentation")]
    public bool AllowFragmentation { get => field; set => SetProperty(ref field, value); }
}

public sealed class UnixListenerConfig : ListenerConfigBase
{
    public UnixListenerConfig() : base("unix")
    {
    }

    [JsonPropertyName("owner"), JsonConverter(typeof(IntOrStringJsonConverter))]
    public string Owner { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("group"), JsonConverter(typeof(IntOrStringJsonConverter))]
    public string Group { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("mode")]
    public string Mode { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("disableInitialPayloadWait")]
    public bool DisableInitialPayloadWait { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("initialPayloadWaitTimeout")]
    public string InitialPayloadWaitTimeout { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("initialPayloadWaitBufferSize")]
    public int InitialPayloadWaitBufferSize { get => field; set => SetProperty(ref field, value); }
}

// ---------------------------------------------------------------------------
// Clients
// ---------------------------------------------------------------------------

public sealed class ClientConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("protocol"), CfgRequired]
    public string Protocol { get => field; set => SetProperty(ref field, value ?? ""); } = "2022-blake3-aes-128-gcm";

    [JsonPropertyName("network")]
    public string Network { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("endpoint")]
    public string Endpoint { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("tcpAddress")]
    public string TcpAddress { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("udpAddress")]
    public string UdpAddress { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("overrideResolverDialAddress")]
    public string OverrideResolverDialAddress { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("dialerFwmark")]
    public int DialerFwmark { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("dialerTrafficClass")]
    public int DialerTrafficClass { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("enableTCP")]
    public bool EnableTcp { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("tcpPathMTUDiscovery")]
    public string TcpPathMtuDiscovery { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("dialerTFO")]
    public bool DialerTfo { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("tcpFastOpenFallback")]
    public bool TcpFastOpenFallback { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("multipathTCP")]
    public bool MultipathTcp { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("allowSegmentedFixedLengthHeader")]
    public bool AllowSegmentedFixedLengthHeader { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("enableUDP")]
    public bool EnableUdp { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("udpPathMTUDiscovery")]
    public string UdpPathMtuDiscovery { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("allowFragmentation")]
    public bool AllowFragmentation { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("mtu")]
    public int Mtu { get => field; set => SetProperty(ref field, value); } = 1492;

    [JsonPropertyName("socks5")]
    public Socks5ClientConfig Socks5 { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("http")]
    public HttpProxyClientConfig Http { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("psk")]
    public string Psk { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("iPSKs")]
    public ObservableCollection<string> IPsks { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("paddingPolicy")]
    public string PaddingPolicy { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("slidingWindowFilterSize")]
    public ulong SlidingWindowFilterSize { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("unsafeRequestStreamPrefix")]
    public string UnsafeRequestStreamPrefix { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("unsafeResponseStreamPrefix")]
    public string UnsafeResponseStreamPrefix { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class Socks5ClientConfig : CfgObject
{
    [JsonPropertyName("username")]
    public string Username { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("password")]
    public string Password { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("enableUserPassAuth")]
    public bool EnableUserPassAuth { get => field; set => SetProperty(ref field, value); }
}

public sealed class HttpProxyClientConfig : CfgObject
{
    [JsonPropertyName("certList")]
    public string CertList { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("rootCAs")]
    public string RootCas { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("serverName")]
    public string ServerName { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("echConfigList")]
    public string EchConfigList { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("username")]
    public string Username { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("password")]
    public string Password { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("useTLS")]
    public bool UseTls { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("useBasicAuth")]
    public bool UseBasicAuth { get => field; set => SetProperty(ref field, value); }
}

// ---------------------------------------------------------------------------
// Client groups
// ---------------------------------------------------------------------------

public sealed class ClientGroupConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("tcp")]
    public TcpClientSelection Tcp { get => field; set => SetProperty(ref field, value ?? new()); } = new();

    [JsonPropertyName("udp")]
    public UdpClientSelection Udp { get => field; set => SetProperty(ref field, value ?? new()); } = new();
}

public sealed class TcpClientSelection : CfgObject
{
    [JsonPropertyName("policy"), CfgRequired]
    public string Policy { get => field; set => SetProperty(ref field, value ?? ""); } = "round-robin";

    [JsonPropertyName("clients"), CfgRequired]
    public ObservableCollection<string> Clients { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("probe")]
    public TcpProbeConfig Probe { get => field; set => SetProperty(ref field, value ?? new()); } = new();
}

public sealed class UdpClientSelection : CfgObject
{
    [JsonPropertyName("policy"), CfgRequired]
    public string Policy { get => field; set => SetProperty(ref field, value ?? ""); } = "round-robin";

    [JsonPropertyName("clients"), CfgRequired]
    public ObservableCollection<string> Clients { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("probe")]
    public UdpProbeConfig Probe { get => field; set => SetProperty(ref field, value ?? new()); } = new();
}

public sealed class TcpProbeConfig : CfgObject
{
    [JsonPropertyName("timeout")]
    public string Timeout { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("interval")]
    public string Interval { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("concurrency")]
    public int Concurrency { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("address")]
    public string Address { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("escapedPath")]
    public string EscapedPath { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("host")]
    public string Host { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class UdpProbeConfig : CfgObject
{
    [JsonPropertyName("timeout")]
    public string Timeout { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("interval")]
    public string Interval { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("concurrency")]
    public int Concurrency { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("address")]
    public string Address { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

// ---------------------------------------------------------------------------
// DNS
// ---------------------------------------------------------------------------

public sealed class ResolverConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("type")]
    public string Type { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("addrPort")]
    public string AddrPort { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("tcpClientName")]
    public string TcpClientName { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("udpClientName")]
    public string UdpClientName { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("cacheSize")]
    public int CacheSize { get => field; set => SetProperty(ref field, value); }
}

// ---------------------------------------------------------------------------
// Router
// ---------------------------------------------------------------------------

public sealed class RouterConfig : CfgObject
{
    [JsonPropertyName("defaultTCPClientName")]
    public string DefaultTcpClientName { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("defaultUDPClientName")]
    public string DefaultUdpClientName { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("geoLite2CountryDbPath")]
    public string GeoLite2CountryDbPath { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("domainSets")]
    public ObservableCollection<DomainSetConfig> DomainSets { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("prefixSets")]
    public ObservableCollection<PrefixSetConfig> PrefixSets { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("routes")]
    public ObservableCollection<RouteConfig> Routes { get => field; set => SetProperty(ref field, value ?? []); } = [];
}

public sealed class DomainSetConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("type")]
    public string Type { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("path"), CfgRequired]
    public string Path { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class PrefixSetConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("path"), CfgRequired]
    public string Path { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class RouteConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("network")]
    public string Network { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("client"), CfgRequired]
    public string Client { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("resolver")]
    public string Resolver { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("fromServers")]
    public ObservableCollection<string> FromServers { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("fromUsers")]
    public ObservableCollection<string> FromUsers { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("fromPorts")]
    public ObservableCollection<int> FromPorts { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("fromPortRanges")]
    public string FromPortRanges { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("fromPrefixes")]
    public ObservableCollection<string> FromPrefixes { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("fromPrefixSets")]
    public ObservableCollection<string> FromPrefixSets { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("fromGeoIPCountries")]
    public ObservableCollection<string> FromGeoIpCountries { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toPorts")]
    public ObservableCollection<int> ToPorts { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toPortRanges")]
    public string ToPortRanges { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("toDomains")]
    public ObservableCollection<string> ToDomains { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toDomainSets")]
    public ObservableCollection<string> ToDomainSets { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toMatchedDomainExpectedPrefixes")]
    public ObservableCollection<string> ToMatchedDomainExpectedPrefixes { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toMatchedDomainExpectedPrefixSets")]
    public ObservableCollection<string> ToMatchedDomainExpectedPrefixSets { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toMatchedDomainExpectedGeoIPCountries")]
    public ObservableCollection<string> ToMatchedDomainExpectedGeoIpCountries { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toPrefixes")]
    public ObservableCollection<string> ToPrefixes { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toPrefixSets")]
    public ObservableCollection<string> ToPrefixSets { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("toGeoIPCountries")]
    public ObservableCollection<string> ToGeoIpCountries { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("disableNameResolutionForIPRules")]
    public bool DisableNameResolutionForIpRules { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertFromServers")]
    public bool InvertFromServers { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertFromUsers")]
    public bool InvertFromUsers { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertFromPrefixes")]
    public bool InvertFromPrefixes { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertFromGeoIPCountries")]
    public bool InvertFromGeoIpCountries { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertFromPorts")]
    public bool InvertFromPorts { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertToDomains")]
    public bool InvertToDomains { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertToMatchedDomainExpectedPrefixes")]
    public bool InvertToMatchedDomainExpectedPrefixes { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertToMatchedDomainExpectedGeoIPCountries")]
    public bool InvertToMatchedDomainExpectedGeoIpCountries { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertToPrefixes")]
    public bool InvertToPrefixes { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertToGeoIPCountries")]
    public bool InvertToGeoIpCountries { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("invertToPorts")]
    public bool InvertToPorts { get => field; set => SetProperty(ref field, value); }
}

// ---------------------------------------------------------------------------
// REST API
// ---------------------------------------------------------------------------

public sealed class ApiConfig : CfgObject
{
    [JsonPropertyName("enabled"), CfgRequired]
    public bool Enabled { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("debugPprof")]
    public bool DebugPprof { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("trustedProxies")]
    public ObservableCollection<string> TrustedProxies { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("realIPHeaderKey")]
    public string RealIpHeaderKey { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("staticPath")]
    public string StaticPath { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("secretPath")]
    public string SecretPath { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("listeners"), CfgRequired]
    public ObservableCollection<ApiListenerConfig> Listeners { get => field; set => SetProperty(ref field, value ?? []); } = [];
}

public sealed class ApiListenerConfig : CfgObject
{
    [JsonPropertyName("network"), CfgRequired]
    public string Network { get => field; set => SetProperty(ref field, value ?? ""); } = "tcp";

    [JsonPropertyName("address"), CfgRequired]
    public string Address { get => field; set => SetProperty(ref field, value ?? ""); } = "127.0.0.1:8081";

    [JsonPropertyName("fwmark")]
    public int Fwmark { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("trafficClass")]
    public int TrafficClass { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("fastOpenBacklog")]
    public int FastOpenBacklog { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("deferAcceptSecs")]
    public int DeferAcceptSecs { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("userTimeoutMsecs")]
    public int UserTimeoutMsecs { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("certList")]
    public string CertList { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("clientCAs")]
    public string ClientCas { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("encryptedClientHelloKeys")]
    public ObservableCollection<EncryptedClientHelloKey> EncryptedClientHelloKeys { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("enableTLS")]
    public bool EnableTls { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("requireAndVerifyClientCert")]
    public bool RequireAndVerifyClientCert { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("reusePort")]
    public bool ReusePort { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("fastOpen")]
    public bool FastOpen { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("fastOpenFallback")]
    public bool FastOpenFallback { get => field; set => SetProperty(ref field, value); }

    [JsonPropertyName("multipath")]
    public bool Multipath { get => field; set => SetProperty(ref field, value); }
}

// ---------------------------------------------------------------------------
// TLS certificates
// ---------------------------------------------------------------------------

public sealed class CertStoreConfig : CfgObject
{
    [JsonPropertyName("certLists")]
    public ObservableCollection<CertListConfig> CertLists { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("x509CertPools")]
    public ObservableCollection<X509PoolConfig> X509CertPools { get => field; set => SetProperty(ref field, value ?? []); } = [];
}

public sealed class CertListConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("certs"), CfgRequired]
    public ObservableCollection<CertConfig> Certs { get => field; set => SetProperty(ref field, value ?? []); } = [];

    [JsonPropertyName("reloadable")]
    public bool Reloadable { get => field; set => SetProperty(ref field, value); }
}

public sealed class CertConfig : CfgObject
{
    [JsonPropertyName("certPath"), CfgRequired]
    public string CertPath { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("keyPath"), CfgRequired]
    public string KeyPath { get => field; set => SetProperty(ref field, value ?? ""); } = "";
}

public sealed class X509PoolConfig : CfgObject
{
    [JsonPropertyName("name"), CfgRequired]
    public string Name { get => field; set => SetProperty(ref field, value ?? ""); } = "";

    [JsonPropertyName("certPaths"), CfgRequired]
    public ObservableCollection<string> CertPaths { get => field; set => SetProperty(ref field, value ?? []); } = [];
}
