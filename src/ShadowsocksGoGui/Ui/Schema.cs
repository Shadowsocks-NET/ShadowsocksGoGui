using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using ShadowsocksGoGui.Models;

namespace ShadowsocksGoGui.Ui;

public enum FieldKind
{
    Text,
    MultilineText,
    Integer,
    Mtu,
    Bool,
    Choice,
    Duration,
    Psk,
    Base64,
    Secret,
    SecretList,
    StringList,
    IntList,
    PrefixList,
    PortList,
    Path,
    Folder,
    Object,
    ObjectList,
    CustomDomainSets,
    CustomPrefixSets,
    CertPemList,
}

public sealed class FieldSpec
{
    public string Prop { get; init; } = "";
    public FieldKind Kind { get; init; } = FieldKind.Text;
    public string[] Options { get; init; } = Array.Empty<string>();
    public string OptionsScope { get; init; } = "";
    public string OptionsSource { get; init; } = "";
    public bool AllowEmpty { get; init; }
    public long Min { get; init; } = long.MinValue;
    public long Max { get; init; } = long.MaxValue;
    public string? Placeholder { get; init; }
    public string? ObjectType { get; init; }
    public Func<CfgObject>? Factory { get; init; }
    public bool FullWidth { get; init; }
}

public sealed class GroupSpec
{
    public string? TitleKey { get; init; }
    public string? DescKey { get; init; }
    public bool Advanced { get; init; }
    public Func<CfgObject, bool>? Visible { get; init; }
    public FieldSpec[] Fields { get; init; } = Array.Empty<FieldSpec>();
}

public sealed class TypeSpec
{
    public string Key { get; init; } = "";
    public GroupSpec[] Groups { get; init; } = Array.Empty<GroupSpec>();
}

public static class Schema
{
    private static readonly string[] NetworksIp = { "", "ip", "ip4", "ip6" };
    private static readonly string[] NetworksTcp = { "tcp", "tcp4", "tcp6" };
    private static readonly string[] NetworksUdp = { "udp", "udp4", "udp6" };
    private static readonly string[] NetworksUnix = { "unix", "unixpacket" };
    private static readonly string[] NetworksRoute = { "", "tcp", "udp" };
    private static readonly string[] NetworksApi = { "tcp", "tcp4" };
    private static readonly string[] PmtudModes = { "", "default", "system", "dont", "do", "probe", "want", "interface", "omit" };
    private static readonly string[] PaddingPolicies = { "", "PadPlainDNS", "PadAll", "NoPadding" };
    private static readonly string[] RejectPolicies = { "", "JustClose", "ForceReset", "CloseWriteDrain", "ReplyWithGibberish" };
    private static readonly string[] BatchModes = { "", "no", "sendmmsg" };
    private static readonly string[] GroupPolicies = { "round-robin", "random", "availability", "latency", "min-max-latency" };
    private static readonly string[] ResolverTypes = { "", "plain", "system" };
    private static readonly string[] DomainSetTypes = { "", "text", "gob" };

    private static FieldSpec F(string prop) => new() { Prop = prop };

    private static FieldSpec Choice(string prop, string[] options, string scope, bool allowEmpty = true) =>
        new() { Prop = prop, Kind = FieldKind.Choice, Options = options, OptionsScope = scope, AllowEmpty = allowEmpty };

    private static FieldSpec Source(string prop, string source, bool allowEmpty = false) =>
        new() { Prop = prop, Kind = FieldKind.Choice, OptionsSource = source, AllowEmpty = allowEmpty };

    private static FieldSpec ListOf(string prop, FieldKind kind) => new() { Prop = prop, Kind = kind };

    public static readonly TypeSpec Server = new()
    {
        Key = "server",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.basic",
                Fields = new[]
                {
                    F("name"),
                    Choice("protocol", Protocols.ServerProtocols, "serverProtocol", false),
                    new FieldSpec { Prop = "mtu", Kind = FieldKind.Mtu, Min = 0, Max = 65535 },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.listeners",
                Fields = new[]
                {
                    new FieldSpec { Prop = "tcpListeners", Kind = FieldKind.ObjectList, ObjectType = "tcpListener", Factory = () => new TcpListenerConfig { Network = "tcp", Address = ":1080" } },
                    new FieldSpec { Prop = "udpListeners", Kind = FieldKind.ObjectList, ObjectType = "udpListener", Factory = () => new UdpListenerConfig { Network = "udp", Address = ":1080" } },
                    new FieldSpec { Prop = "unixListeners", Kind = FieldKind.ObjectList, ObjectType = "unixListener", Factory = () => new UnixListenerConfig { Network = "unix", Address = "/tmp/shadowsocks-go.sock" } },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.direct",
                Visible = o => o is ServerConfig s && Protocols.IsDirect(s.Protocol),
                Fields = new[] { F("tunnelRemoteAddress"), F("tunnelUdpTargetOnly") },
            },
            new GroupSpec
            {
                TitleKey = "section.ss2022",
                Visible = o => o is ServerConfig s && Protocols.IsSs2022(s.Protocol),
                Fields = new[]
                {
                    new FieldSpec { Prop = "psk", Kind = FieldKind.Psk },
                    new FieldSpec { Prop = "UPskStorePath", Kind = FieldKind.Path },
                    Choice("paddingPolicy", PaddingPolicies, "paddingPolicy"),
                    Choice("rejectPolicy", RejectPolicies, "rejectPolicy"),
                    new FieldSpec { Prop = "slidingWindowFilterSize", Kind = FieldKind.Integer, Min = 0, Max = long.MaxValue },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.socks5",
                Visible = o => o is ServerConfig s && Protocols.IsSocks5(s.Protocol),
                Fields = new[] { new FieldSpec { Prop = "socks5", Kind = FieldKind.Object, ObjectType = "socks5Server" } },
            },
            new GroupSpec
            {
                TitleKey = "section.http",
                Visible = o => o is ServerConfig s && Protocols.IsHttp(s.Protocol),
                Fields = new[] { new FieldSpec { Prop = "http", Kind = FieldKind.Object, ObjectType = "httpServer" } },
            },
            new GroupSpec
            {
                TitleKey = "section.unsafe",
                Advanced = true,
                Visible = o => o is ServerConfig s && Protocols.IsSs2022(s.Protocol),
                Fields = new[]
                {
                    F("allowSegmentedFixedLengthHeader"),
                    F("unsafeFallbackAddress"),
                    new FieldSpec { Prop = "unsafeRequestStreamPrefix", Kind = FieldKind.Base64 },
                    new FieldSpec { Prop = "unsafeResponseStreamPrefix", Kind = FieldKind.Base64 },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.legacy",
                DescKey = "section.legacyDesc",
                Advanced = true,
                Fields = new[]
                {
                    F("listen"),
                    F("enableTcp"),
                    F("listenerTfo"),
                    F("disableInitialPayloadWait"),
                    F("enableUdp"),
                    new FieldSpec { Prop = "natTimeoutSec", Kind = FieldKind.Integer, Min = 0, Max = 86400 },
                    Choice("udpBatchMode", BatchModes, "batchMode"),
                    new FieldSpec { Prop = "udpRelayBatchSize", Kind = FieldKind.Integer, Min = 0, Max = 1024 },
                    new FieldSpec { Prop = "udpServerRecvBatchSize", Kind = FieldKind.Integer, Min = 0, Max = 1024 },
                    new FieldSpec { Prop = "udpSendChannelCapacity", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                    F("listenerFwmark"),
                    F("listenerTrafficClass"),
                },
            },
        },
    };

    public static readonly TypeSpec Client = new()
    {
        Key = "client",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.basic",
                Fields = new[]
                {
                    F("name"),
                    Choice("protocol", Protocols.ClientProtocols, "clientProtocol", false),
                    Choice("network", NetworksIp, "clientNetwork"),
                    new FieldSpec { Prop = "mtu", Kind = FieldKind.Mtu, Min = 0, Max = 65535 },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.address",
                Fields = new[]
                {
                    F("endpoint"),
                    F("tcpAddress"),
                    F("udpAddress"),
                    F("overrideResolverDialAddress"),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.tcp",
                Fields = new[]
                {
                    F("enableTcp"),
                    F("dialerTfo"),
                    F("tcpFastOpenFallback"),
                    F("multipathTcp"),
                    Choice("tcpPathMtuDiscovery", PmtudModes, "pmtud"),
                    new FieldSpec
                    {
                        Prop = "allowSegmentedFixedLengthHeader",
                        Kind = FieldKind.Bool,
                        ObjectType = null,
                    },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.udp",
                Fields = new[]
                {
                    F("enableUdp"),
                    Choice("udpPathMtuDiscovery", PmtudModes, "pmtud"),
                    F("allowFragmentation"),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.ss2022",
                Visible = o => o is ClientConfig c && Protocols.IsSs2022(c.Protocol),
                Fields = new[]
                {
                    new FieldSpec { Prop = "psk", Kind = FieldKind.Psk },
                    new FieldSpec { Prop = "IPsks", Kind = FieldKind.SecretList },
                    Choice("paddingPolicy", PaddingPolicies, "paddingPolicy"),
                    new FieldSpec { Prop = "slidingWindowFilterSize", Kind = FieldKind.Integer, Min = 0, Max = long.MaxValue },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.socks5",
                Visible = o => o is ClientConfig c && Protocols.IsSocks5(c.Protocol),
                Fields = new[] { new FieldSpec { Prop = "socks5", Kind = FieldKind.Object, ObjectType = "socks5Client" } },
            },
            new GroupSpec
            {
                TitleKey = "section.http",
                Visible = o => o is ClientConfig c && Protocols.IsHttp(c.Protocol),
                Fields = new[] { new FieldSpec { Prop = "http", Kind = FieldKind.Object, ObjectType = "httpClient" } },
            },
            new GroupSpec
            {
                TitleKey = "section.socket",
                Advanced = true,
                Fields = new[]
                {
                    F("dialerFwmark"),
                    F("dialerTrafficClass"),
                    new FieldSpec { Prop = "unsafeRequestStreamPrefix", Kind = FieldKind.Base64, ObjectType = null },
                    new FieldSpec { Prop = "unsafeResponseStreamPrefix", Kind = FieldKind.Base64, ObjectType = null },
                },
            },
        },
    };

    public static readonly TypeSpec TcpListener = new()
    {
        Key = "tcpListener",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.basic",
                Fields = new[] { Choice("network", NetworksTcp, "listenerTcp", false), F("address") },
            },
            new GroupSpec
            {
                TitleKey = "section.perf",
                Advanced = true,
                Fields = new[]
                {
                    F("fastOpen"),
                    F("fastOpenFallback"),
                    new FieldSpec { Prop = "fastOpenBacklog", Kind = FieldKind.Integer, Min = -1, Max = 65535 },
                    F("multipath"),
                    F("reusePort"),
                    Choice("pathMtuDiscovery", PmtudModes, "pmtud"),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.linux",
                Advanced = true,
                Fields = new[]
                {
                    new FieldSpec { Prop = "deferAcceptSecs", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                    new FieldSpec { Prop = "userTimeoutMsecs", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                    F("fwmark"),
                    F("trafficClass"),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.payload",
                Advanced = true,
                Fields = new[]
                {
                    F("disableInitialPayloadWait"),
                    new FieldSpec { Prop = "initialPayloadWaitTimeout", Kind = FieldKind.Duration },
                    new FieldSpec { Prop = "initialPayloadWaitBufferSize", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                },
            },
        },
    };

    public static readonly TypeSpec UdpListener = new()
    {
        Key = "udpListener",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.basic",
                Fields = new[] { Choice("network", NetworksUdp, "listenerUdp", false), F("address") },
            },
            new GroupSpec
            {
                TitleKey = "section.nat",
                Fields = new[]
                {
                    new FieldSpec { Prop = "natTimeout", Kind = FieldKind.Duration },
                    Choice("batchMode", BatchModes, "batchMode"),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.perf",
                Advanced = true,
                Fields = new[]
                {
                    new FieldSpec { Prop = "relayBatchSize", Kind = FieldKind.Integer, Min = 0, Max = 1024 },
                    new FieldSpec { Prop = "serverRecvBatchSize", Kind = FieldKind.Integer, Min = 0, Max = 1024 },
                    new FieldSpec { Prop = "sendChannelCapacity", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.socket",
                Advanced = true,
                Fields = new[]
                {
                    F("fwmark"),
                    F("trafficClass"),
                    F("reusePort"),
                    Choice("pathMtuDiscovery", PmtudModes, "pmtud"),
                    F("allowFragmentation"),
                },
            },
        },
    };

    public static readonly TypeSpec UnixListener = new()
    {
        Key = "unixListener",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.basic",
                Fields = new[] { Choice("network", NetworksUnix, "listenerUnix", false), F("address") },
            },
            new GroupSpec
            {
                TitleKey = "section.permissions",
                Advanced = true,
                Fields = new[] { F("owner"), F("group"), F("mode") },
            },
            new GroupSpec
            {
                TitleKey = "section.payload",
                Advanced = true,
                Fields = new[]
                {
                    F("disableInitialPayloadWait"),
                    new FieldSpec { Prop = "initialPayloadWaitTimeout", Kind = FieldKind.Duration },
                    new FieldSpec { Prop = "initialPayloadWaitBufferSize", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                },
            },
        },
    };

    public static readonly TypeSpec User = new()
    {
        Key = "user",
        Groups = new[]
        {
            new GroupSpec { Fields = new[] { F("username"), new FieldSpec { Prop = "password", Kind = FieldKind.Secret } } },
        },
    };

    public static readonly TypeSpec Socks5Server = new()
    {
        Key = "socks5Server",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    new FieldSpec { Prop = "users", Kind = FieldKind.ObjectList, ObjectType = "user", Factory = () => new UserInfo() },
                    F("enableUserPassAuth"),
                },
            },
        },
    };

    public static readonly TypeSpec HttpServer = new()
    {
        Key = "httpServer",
        Groups = new[]
        {
            new GroupSpec { Fields = new[] { F("enableBasicAuth"), F("enableTls"), Source("certList", "certLists", true), Source("clientCas", "caPools", true), F("requireAndVerifyClientCert") } },
            new GroupSpec
            {
                TitleKey = "section.users",
                Fields = new[] { new FieldSpec { Prop = "users", Kind = FieldKind.ObjectList, ObjectType = "user", Factory = () => new UserInfo() } },
            },
            new GroupSpec
            {
                TitleKey = "section.ech",
                Advanced = true,
                Fields = new[] { new FieldSpec { Prop = "encryptedClientHelloKeys", Kind = FieldKind.ObjectList, ObjectType = "echKey", Factory = () => new EncryptedClientHelloKey() } },
            },
        },
    };

    public static readonly TypeSpec EchKey = new()
    {
        Key = "echKey",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    new FieldSpec { Prop = "config", Kind = FieldKind.Base64 },
                    new FieldSpec { Prop = "privateKey", Kind = FieldKind.Secret },
                    F("sendAsRetry"),
                },
            },
        },
    };

    public static readonly TypeSpec Socks5Client = new()
    {
        Key = "socks5Client",
        Groups = new[]
        {
            new GroupSpec { Fields = new[] { F("enableUserPassAuth"), F("username"), new FieldSpec { Prop = "password", Kind = FieldKind.Secret } } },
        },
    };

    public static readonly TypeSpec HttpClient = new()
    {
        Key = "httpClient",
        Groups = new[]
        {
            new GroupSpec { Fields = new[] { F("useTls"), F("serverName"), F("useBasicAuth"), F("username"), new FieldSpec { Prop = "password", Kind = FieldKind.Secret } } },
            new GroupSpec
            {
                TitleKey = "section.tlsCert",
                Fields = new[] { Source("certList", "certLists", true), Source("rootCas", "caPools", true), new FieldSpec { Prop = "echConfigList", Kind = FieldKind.Base64 } },
            },
        },
    };

    public static readonly TypeSpec ClientGroup = new()
    {
        Key = "clientGroup",
        Groups = new[]
        {
            new GroupSpec { Fields = new[] { F("name") } },
            new GroupSpec { TitleKey = "section.tcp", Fields = new[] { new FieldSpec { Prop = "tcp", Kind = FieldKind.Object, ObjectType = "tcpSelection" } } },
            new GroupSpec { TitleKey = "section.udp", Fields = new[] { new FieldSpec { Prop = "udp", Kind = FieldKind.Object, ObjectType = "udpSelection" } } },
        },
    };

    public static readonly TypeSpec TcpSelection = new()
    {
        Key = "tcpSelection",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    Choice("policy", GroupPolicies, "groupPolicy", false),
                    new FieldSpec { Prop = "clients", Kind = FieldKind.StringList, OptionsSource = "clientsOnly" },
                    new FieldSpec { Prop = "probe", Kind = FieldKind.Object, ObjectType = "tcpProbe" },
                },
            },
        },
    };

    public static readonly TypeSpec UdpSelection = new()
    {
        Key = "udpSelection",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    Choice("policy", GroupPolicies, "groupPolicy", false),
                    new FieldSpec { Prop = "clients", Kind = FieldKind.StringList, OptionsSource = "clientsOnly" },
                    new FieldSpec { Prop = "probe", Kind = FieldKind.Object, ObjectType = "udpProbe" },
                },
            },
        },
    };

    public static readonly TypeSpec TcpProbe = new()
    {
        Key = "tcpProbe",
        Groups = new[]
        {
            new GroupSpec
            {
                Advanced = true,
                Fields = new[]
                {
                    new FieldSpec { Prop = "timeout", Kind = FieldKind.Duration },
                    new FieldSpec { Prop = "interval", Kind = FieldKind.Duration },
                    new FieldSpec { Prop = "concurrency", Kind = FieldKind.Integer, Min = 0, Max = 1024 },
                    F("address"),
                    F("escapedPath"),
                    F("host"),
                },
            },
        },
    };

    public static readonly TypeSpec UdpProbe = new()
    {
        Key = "udpProbe",
        Groups = new[]
        {
            new GroupSpec
            {
                Advanced = true,
                Fields = new[]
                {
                    new FieldSpec { Prop = "timeout", Kind = FieldKind.Duration },
                    new FieldSpec { Prop = "interval", Kind = FieldKind.Duration },
                    new FieldSpec { Prop = "concurrency", Kind = FieldKind.Integer, Min = 0, Max = 1024 },
                    F("address"),
                },
            },
        },
    };

    public static readonly TypeSpec Resolver = new()
    {
        Key = "resolver",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    F("name"),
                    Choice("type", ResolverTypes, "resolverType"),
                    F("addrPort"),
                    Source("tcpClientName", "clients", true),
                    Source("udpClientName", "clients", true),
                    new FieldSpec { Prop = "cacheSize", Kind = FieldKind.Integer, Min = -1, Max = int.MaxValue },
                },
            },
        },
    };

    public static readonly TypeSpec Router = new()
    {
        Key = "router",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.defaults",
                Fields = new[]
                {
                    Source("defaultTcpClientName", "outboundClients", true),
                    Source("defaultUdpClientName", "outboundClients", true),
                    new FieldSpec { Prop = "geoLite2CountryDbPath", Kind = FieldKind.Path },
                },
            },
            new GroupSpec
            {
                Fields = new[]
                {
                    new FieldSpec { Prop = "domainSets", Kind = FieldKind.CustomDomainSets },
                    new FieldSpec { Prop = "prefixSets", Kind = FieldKind.CustomPrefixSets },
                },
            },
            new GroupSpec
            {
                Fields = new[]
                {
                    new FieldSpec { Prop = "routes", Kind = FieldKind.ObjectList, ObjectType = "route", Factory = () => new RouteConfig { Name = "", Client = "" } },
                },
            },
        },
    };

    public static readonly TypeSpec Route = new()
    {
        Key = "route",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.routeBasic",
                Fields = new[]
                {
                    F("name"),
                    Choice("network", NetworksRoute, "routeNetwork"),
                    Source("client", "outboundClients", false),
                    Source("resolver", "resolvers", true),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.matchSource",
                Fields = new[]
                {
                    new FieldSpec { Prop = "fromServers", Kind = FieldKind.StringList, OptionsSource = "servers" },
                    new FieldSpec { Prop = "fromUsers", Kind = FieldKind.StringList },
                    new FieldSpec { Prop = "fromPorts", Kind = FieldKind.PortList },
                    F("fromPortRanges"),
                    new FieldSpec { Prop = "fromPrefixes", Kind = FieldKind.PrefixList },
                    new FieldSpec { Prop = "fromPrefixSets", Kind = FieldKind.StringList, OptionsSource = "libraryPrefixSets" },
                    new FieldSpec { Prop = "fromGeoIpCountries", Kind = FieldKind.StringList },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.matchDestination",
                Fields = new[]
                {
                    new FieldSpec { Prop = "toPorts", Kind = FieldKind.PortList },
                    F("toPortRanges"),
                    new FieldSpec { Prop = "toDomains", Kind = FieldKind.StringList },
                    new FieldSpec { Prop = "toDomainSets", Kind = FieldKind.StringList, OptionsSource = "libraryDomainSets" },
                    new FieldSpec { Prop = "toPrefixes", Kind = FieldKind.PrefixList },
                    new FieldSpec { Prop = "toPrefixSets", Kind = FieldKind.StringList, OptionsSource = "libraryPrefixSets" },
                    new FieldSpec { Prop = "toGeoIpCountries", Kind = FieldKind.StringList },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.domainExpect",
                Advanced = true,
                Fields = new[]
                {
                    new FieldSpec { Prop = "toMatchedDomainExpectedPrefixes", Kind = FieldKind.PrefixList },
                    new FieldSpec { Prop = "toMatchedDomainExpectedPrefixSets", Kind = FieldKind.StringList, OptionsSource = "libraryPrefixSets" },
                    new FieldSpec { Prop = "toMatchedDomainExpectedGeoIpCountries", Kind = FieldKind.StringList },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.options",
                Fields = new[] { F("disableNameResolutionForIpRules") },
            },
            new GroupSpec
            {
                TitleKey = "section.invert",
                Advanced = true,
                Fields = new[]
                {
                    F("invertFromServers"),
                    F("invertFromUsers"),
                    F("invertFromPrefixes"),
                    F("invertFromGeoIpCountries"),
                    F("invertFromPorts"),
                    F("invertToDomains"),
                    F("invertToMatchedDomainExpectedPrefixes"),
                    F("invertToMatchedDomainExpectedGeoIpCountries"),
                    F("invertToPrefixes"),
                    F("invertToGeoIpCountries"),
                    F("invertToPorts"),
                },
            },
        },
    };

    public static readonly TypeSpec Api = new()
    {
        Key = "api",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    F("enabled"),
                    F("debugPprof"),
                    new FieldSpec { Prop = "trustedProxies", Kind = FieldKind.PrefixList },
                    F("realIpHeaderKey"),
                    new FieldSpec { Prop = "staticPath", Kind = FieldKind.Folder },
                    new FieldSpec { Prop = "secretPath", Kind = FieldKind.Secret },
                },
            },
            new GroupSpec
            {
                Fields = new[]
                {
                    new FieldSpec
                    {
                        Prop = "listeners",
                        Kind = FieldKind.ObjectList,
                        ObjectType = "apiListener",
                        Factory = () => new ApiListenerConfig { Network = "tcp", Address = "127.0.0.1:8081" },
                    },
                },
            },
        },
    };

    public static readonly TypeSpec ApiListener = new()
    {
        Key = "apiListener",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[] { Choice("network", NetworksApi, "apiNetwork", false), F("address") },
            },
            new GroupSpec
            {
                TitleKey = "section.tlsCert",
                Fields = new[]
                {
                    F("enableTls"),
                    Source("certList", "certLists", true),
                    Source("clientCas", "caPools", true),
                    F("requireAndVerifyClientCert"),
                },
            },
            new GroupSpec
            {
                TitleKey = "section.ech",
                Advanced = true,
                Fields = new[] { new FieldSpec { Prop = "encryptedClientHelloKeys", Kind = FieldKind.ObjectList, ObjectType = "echKey", Factory = () => new EncryptedClientHelloKey() } },
            },
            new GroupSpec
            {
                TitleKey = "section.socket",
                Advanced = true,
                Fields = new[]
                {
                    F("fwmark"),
                    F("trafficClass"),
                    F("reusePort"),
                    F("fastOpen"),
                    F("fastOpenFallback"),
                    F("multipath"),
                    new FieldSpec { Prop = "fastOpenBacklog", Kind = FieldKind.Integer, Min = -1, Max = 65535 },
                    new FieldSpec { Prop = "deferAcceptSecs", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                    new FieldSpec { Prop = "userTimeoutMsecs", Kind = FieldKind.Integer, Min = 0, Max = int.MaxValue },
                },
            },
        },
    };

    public static readonly TypeSpec CertStore = new()
    {
        Key = "certStore",
        Groups = new[]
        {
            new GroupSpec
            {
                TitleKey = "section.certLists",
                Fields = new[]
                {
                    new FieldSpec
                    {
                        Prop = "certLists",
                        Kind = FieldKind.ObjectList,
                        ObjectType = "certList",
                        Factory = () => new CertListConfig { Name = "cert" },
                    },
                },
            },
            new GroupSpec
            {
                TitleKey = "section.caPools",
                Fields = new[]
                {
                    new FieldSpec
                    {
                        Prop = "x509CertPools",
                        Kind = FieldKind.ObjectList,
                        ObjectType = "pool",
                        Factory = () => new X509PoolConfig { Name = "ca" },
                    },
                },
            },
        },
    };

    public static readonly TypeSpec CertList = new()
    {
        Key = "certList",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    F("name"),
                    F("reloadable"),
                    new FieldSpec
                    {
                        Prop = "certs",
                        Kind = FieldKind.CertPemList,
                        ObjectType = "cert",
                        Factory = () => new CertConfig(),
                    },
                },
            },
        },
    };

    public static readonly TypeSpec Cert = new()
    {
        Key = "cert",
        Groups = new[]
        {
            new GroupSpec { Fields = new[] { new FieldSpec { Prop = "certPath", Kind = FieldKind.Path }, new FieldSpec { Prop = "keyPath", Kind = FieldKind.Path } } },
        },
    };

    public static readonly TypeSpec Pool = new()
    {
        Key = "pool",
        Groups = new[]
        {
            new GroupSpec
            {
                Fields = new[]
                {
                    F("name"),
                    new FieldSpec { Prop = "certPaths", Kind = FieldKind.StringList, OptionsSource = "files" },
                },
            },
        },
    };

    public static readonly TypeSpec Stats = new()
    {
        Key = "stats",
        Groups = new[] { new GroupSpec { Fields = new[] { F("enabled") } } },
    };

    internal static readonly FrozenDictionary<Type, TypeSpec> ByType = new Dictionary<Type, TypeSpec>
    {
        [typeof(ServerConfig)] = Server,
        [typeof(ClientConfig)] = Client,
        [typeof(TcpListenerConfig)] = TcpListener,
        [typeof(UdpListenerConfig)] = UdpListener,
        [typeof(UnixListenerConfig)] = UnixListener,
        [typeof(UserInfo)] = User,
        [typeof(Socks5ServerConfig)] = Socks5Server,
        [typeof(HttpProxyServerConfig)] = HttpServer,
        [typeof(EncryptedClientHelloKey)] = EchKey,
        [typeof(Socks5ClientConfig)] = Socks5Client,
        [typeof(HttpProxyClientConfig)] = HttpClient,
        [typeof(ClientGroupConfig)] = ClientGroup,
        [typeof(TcpClientSelection)] = TcpSelection,
        [typeof(UdpClientSelection)] = UdpSelection,
        [typeof(TcpProbeConfig)] = TcpProbe,
        [typeof(UdpProbeConfig)] = UdpProbe,
        [typeof(ResolverConfig)] = Resolver,
        [typeof(RouterConfig)] = Router,
        [typeof(RouteConfig)] = Route,
        [typeof(ApiConfig)] = Api,
        [typeof(ApiListenerConfig)] = ApiListener,
        [typeof(CertStoreConfig)] = CertStore,
        [typeof(CertListConfig)] = CertList,
        [typeof(CertConfig)] = Cert,
        [typeof(X509PoolConfig)] = Pool,
        [typeof(StatsConfig)] = Stats,
        [typeof(DomainSetConfig)] = new TypeSpec { Key = "domainSet", Groups = [new GroupSpec { Fields = [F("name"), Choice("type", DomainSetTypes, "domainSetType"), new FieldSpec { Prop = "path", Kind = FieldKind.Path }] }] },
        [typeof(PrefixSetConfig)] = new TypeSpec { Key = "prefixSet", Groups = [new GroupSpec { Fields = [F("name"), new FieldSpec { Prop = "path", Kind = FieldKind.Path }] }] },
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, TypeSpec> ByKey = new Dictionary<string, TypeSpec>(StringComparer.Ordinal)
    {
        ["server"] = Server,
        ["client"] = Client,
        ["tcpListener"] = TcpListener,
        ["udpListener"] = UdpListener,
        ["unixListener"] = UnixListener,
        ["user"] = User,
        ["socks5Server"] = Socks5Server,
        ["httpServer"] = HttpServer,
        ["echKey"] = EchKey,
        ["socks5Client"] = Socks5Client,
        ["httpClient"] = HttpClient,
        ["clientGroup"] = ClientGroup,
        ["tcpSelection"] = TcpSelection,
        ["udpSelection"] = UdpSelection,
        ["tcpProbe"] = TcpProbe,
        ["udpProbe"] = UdpProbe,
        ["resolver"] = Resolver,
        ["router"] = Router,
        ["route"] = Route,
        ["api"] = Api,
        ["apiListener"] = ApiListener,
        ["certStore"] = CertStore,
        ["certList"] = CertList,
        ["cert"] = Cert,
        ["pool"] = Pool,
        ["stats"] = Stats,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static TypeSpec For(Type type) => ByType.TryGetValue(type, out var spec) ? spec : new TypeSpec { Key = type.Name };

    public static TypeSpec ForKey(string key) => ByKey.TryGetValue(key, out var spec) ? spec : new TypeSpec { Key = key };
}
