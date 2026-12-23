using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowsocksGoGui.Services;

public enum SeasonalKind
{
    None,
    NewYear,
    SpringFestival,
    AprilFools,
    DragonBoat,
    MidAutumn,
    Halloween,
    Christmas,
    Secret,
}

public readonly record struct SeasonalPalette(
    string LightBgStart,
    string LightBgEnd,
    string LightBorder,
    string LightAccent,
    string LightSplash,
    string DarkBgStart,
    string DarkBgEnd,
    string DarkBorder,
    string DarkAccent,
    string DarkSplash,
    string[] ParticleColors);

/// <summary>
/// Resolves date-based seasonal Easter eggs (Christmas, Halloween, Spring Festival, etc.)
/// with an optional user override so users can disable or preview any theme anytime.
/// </summary>
public static class SeasonalTheme
{
    public const string ModeAuto = "auto";
    public const string ModeOff = "off";
    public const string ModeNewYear = "newyear";
    public const string ModeSpring = "spring";
    public const string ModeAprilFools = "aprilfools";
    public const string ModeDragonBoat = "dragonboat";
    public const string ModeMidAutumn = "midautumn";
    public const string ModeHalloween = "halloween";
    public const string ModeChristmas = "christmas";

    public static IReadOnlyList<string> Modes { get; } =
    [
        ModeAuto,
        ModeOff,
        ModeChristmas,
        ModeHalloween,
        ModeSpring,
        ModeMidAutumn,
        ModeDragonBoat,
        ModeAprilFools,
        ModeNewYear,
    ];

    private static readonly ChineseLunisolarCalendar Lunar = new();

    private static readonly FrozenDictionary<string, SeasonalKind> OverrideMap =
        new Dictionary<string, SeasonalKind>(StringComparer.OrdinalIgnoreCase)
        {
            [ModeOff] = SeasonalKind.None,
            [ModeNewYear] = SeasonalKind.NewYear,
            [ModeSpring] = SeasonalKind.SpringFestival,
            [ModeAprilFools] = SeasonalKind.AprilFools,
            [ModeDragonBoat] = SeasonalKind.DragonBoat,
            [ModeMidAutumn] = SeasonalKind.MidAutumn,
            [ModeHalloween] = SeasonalKind.Halloween,
            [ModeChristmas] = SeasonalKind.Christmas,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static SeasonalKind Resolve(DateTime localNow, string? settingMode = ModeAuto)
    {
        if (!string.IsNullOrWhiteSpace(settingMode) &&
            !string.Equals(settingMode, ModeAuto, StringComparison.OrdinalIgnoreCase) &&
            OverrideMap.TryGetValue(settingMode.Trim(), out var forced))
        {
            return forced;
        }

        return ResolveByDate(localNow);
    }

    public static SeasonalKind ResolveByDate(DateTime localNow)
    {
        var date = localNow.Date;
        var month = date.Month;
        var day = date.Day;

        // Classic Minecraft Christmas chest window: Dec 24–26.
        if (month == 12 && day is >= 24 and <= 26)
            return SeasonalKind.Christmas;

        // Classic Minecraft Halloween pumpkin window: Oct 31.
        if (month == 10 && day == 31)
            return SeasonalKind.Halloween;

        if (month == 4 && day == 1)
            return SeasonalKind.AprilFools;

        if (month == 1 && day == 1)
            return SeasonalKind.NewYear;

        if (TryGetLunarMonthDay(date, out var lunarMonth, out var lunarDay, out var isLeap))
        {
            // Spring Festival: Lunar New Year's Eve (除夕) through Lantern Festival (元宵节, 1/15).
            if (!isLeap && lunarMonth == 1 && lunarDay is >= 1 and <= 15)
                return SeasonalKind.SpringFestival;

            if (IsLunarNewYearsEve(date))
                return SeasonalKind.SpringFestival;

            if (!isLeap && lunarMonth == 5 && lunarDay == 5)
                return SeasonalKind.DragonBoat;

            if (!isLeap && lunarMonth == 8 && lunarDay == 15)
                return SeasonalKind.MidAutumn;
        }

        return SeasonalKind.None;
    }

    public static bool TryGetLunarMonthDay(DateTime date, out int month, out int day, out bool isLeap)
    {
        month = 0;
        day = 0;
        isLeap = false;
        var d = date.Date;
        if (d < Lunar.MinSupportedDateTime || d > Lunar.MaxSupportedDateTime)
            return false;

        var lunarYear = Lunar.GetYear(d);
        var rawMonth = Lunar.GetMonth(d);
        var leapMonth = Lunar.GetLeapMonth(lunarYear);
        if (leapMonth > 0)
        {
            if (rawMonth == leapMonth)
            {
                month = rawMonth - 1;
                isLeap = true;
            }
            else if (rawMonth > leapMonth)
            {
                month = rawMonth - 1;
            }
            else
            {
                month = rawMonth;
            }
        }
        else
        {
            month = rawMonth;
        }

        day = Lunar.GetDayOfMonth(d);
        return true;
    }

    private static bool IsLunarNewYearsEve(DateTime date)
    {
        var tomorrow = date.Date.AddDays(1);
        return TryGetLunarMonthDay(tomorrow, out var m, out var d, out var isLeap) &&
               !isLeap && m == 1 && d == 1;
    }

    public static string NameKey(SeasonalKind kind) => kind switch
    {
        SeasonalKind.NewYear => "seasonal.name.newyear",
        SeasonalKind.SpringFestival => "seasonal.name.spring",
        SeasonalKind.AprilFools => "seasonal.name.aprilfools",
        SeasonalKind.DragonBoat => "seasonal.name.dragonboat",
        SeasonalKind.MidAutumn => "seasonal.name.midautumn",
        SeasonalKind.Halloween => "seasonal.name.halloween",
        SeasonalKind.Christmas => "seasonal.name.christmas",
        SeasonalKind.Secret => "seasonal.name.secret",
        _ => "",
    };

    public static SeasonalPalette GetPalette(SeasonalKind kind) => kind switch
    {
        SeasonalKind.Christmas => new(
            LightBgStart: "#ECFDF5", LightBgEnd: "#FEF2F2", LightBorder: "#86EFAC", LightAccent: "#DC2626", LightSplash: "#B45309",
            DarkBgStart: "#122620", DarkBgEnd: "#2A151A", DarkBorder: "#2E6F4E", DarkAccent: "#F87171", DarkSplash: "#FDE047",
            ParticleColors: ["#FFFFFF", "#E2E8F0", "#FCA5A5", "#86EFAC", "#FDE047"]),
        SeasonalKind.Halloween => new(
            LightBgStart: "#FFF7ED", LightBgEnd: "#F5F3FF", LightBorder: "#FDBA74", LightAccent: "#EA580C", LightSplash: "#C2410C",
            DarkBgStart: "#27170C", DarkBgEnd: "#1E1630", DarkBorder: "#C2410C", DarkAccent: "#FB923C", DarkSplash: "#FACC15",
            ParticleColors: ["#FB923C", "#FACC15", "#A855F7", "#FDE68A"]),
        SeasonalKind.SpringFestival => new(
            LightBgStart: "#FEF2F2", LightBgEnd: "#FFFBEB", LightBorder: "#FCA5A5", LightAccent: "#DC2626", LightSplash: "#B45309",
            DarkBgStart: "#2D1114", DarkBgEnd: "#291E0F", DarkBorder: "#B91C1C", DarkAccent: "#F87171", DarkSplash: "#FDE047",
            ParticleColors: ["#EF4444", "#FACC15", "#F59E0B", "#FCA5A5"]),
        SeasonalKind.MidAutumn => new(
            LightBgStart: "#EEF2FF", LightBgEnd: "#FFFBEB", LightBorder: "#C7D2FE", LightAccent: "#4F46E5", LightSplash: "#B45309",
            DarkBgStart: "#111633", DarkBgEnd: "#262111", DarkBorder: "#4F46E5", DarkAccent: "#FDE047", DarkSplash: "#FDE047",
            ParticleColors: ["#FDE047", "#FEF08A", "#C7D2FE", "#FBBF24"]),
        SeasonalKind.DragonBoat => new(
            LightBgStart: "#ECFDF5", LightBgEnd: "#F0FDF4", LightBorder: "#6EE7B7", LightAccent: "#059669", LightSplash: "#047857",
            DarkBgStart: "#0D261D", DarkBgEnd: "#112217", DarkBorder: "#059669", DarkAccent: "#34D399", DarkSplash: "#FDE047",
            ParticleColors: ["#34D399", "#6EE7B7", "#FDE047", "#A7F3D0"]),
        SeasonalKind.AprilFools => new(
            LightBgStart: "#FDF4FF", LightBgEnd: "#ECFEFF", LightBorder: "#E879F9", LightAccent: "#C026D3", LightSplash: "#A21CAF",
            DarkBgStart: "#26122B", DarkBgEnd: "#0E252A", DarkBorder: "#A21CAF", DarkAccent: "#E879F9", DarkSplash: "#4ADE80",
            ParticleColors: ["#E879F9", "#4ADE80", "#38BDF8", "#FACC15"]),
        SeasonalKind.NewYear => new(
            LightBgStart: "#EFF6FF", LightBgEnd: "#FFFBEB", LightBorder: "#93C5FD", LightAccent: "#2563EB", LightSplash: "#B45309",
            DarkBgStart: "#101B33", DarkBgEnd: "#271F10", DarkBorder: "#3B82F6", DarkAccent: "#60A5FA", DarkSplash: "#FDE047",
            ParticleColors: ["#60A5FA", "#FACC15", "#F472B6", "#4ADE80"]),
        SeasonalKind.Secret => new(
            LightBgStart: "#ECFEFF", LightBgEnd: "#F0FDF4", LightBorder: "#22D3EE", LightAccent: "#0891B2", LightSplash: "#0E7490",
            DarkBgStart: "#0B252A", DarkBgEnd: "#0D261B", DarkBorder: "#06B6D4", DarkAccent: "#22D3EE", DarkSplash: "#67E8F9",
            ParticleColors: ["#22D3EE", "#4ADE80", "#FDE047", "#A5F3FC"]),
        _ => new(
            LightBgStart: "#FFFFFF", LightBgEnd: "#FFFFFF", LightBorder: "#E3E6EB", LightAccent: "#2563EB", LightSplash: "#B45309",
            DarkBgStart: "#191C22", DarkBgEnd: "#191C22", DarkBorder: "#2A2F39", DarkAccent: "#4F8DF7", DarkSplash: "#FDE047",
            ParticleColors: []),
    };

    private static readonly string[] ChristmasZh =
    [
        "圣诞快乐！Merry X-mas!",
        "箱子已自动换成圣诞礼盒！",
        "Ho Ho Ho! 数据包已送达！",
        "今天延迟和雪花一样轻飘飘",
        "100% 不含苦力怕礼物",
    ];
    private static readonly string[] ChristmasEn =
    [
        "Merry X-mas!",
        "Wrapped like a Christmas chest!",
        "Ho Ho Ho! Packets delivered!",
        "Dashing through the tunnel!",
        "100% Creeper-free gifts!",
    ];

    private static readonly string[] HalloweenZh =
    [
        "不给延迟就捣蛋！OOoooOOO!",
        "戴上南瓜头以防被发现！",
        "BOO! 今天没有丢包鬼",
        "南瓜灯已点亮代理通道",
        "小心身后的 Ssssss...",
    ];
    private static readonly string[] HalloweenEn =
    [
        "OOoooOOO! Spooky!",
        "Wear a pumpkin for stealth!",
        "Trick or ping!",
        "Jack o'Lantern encrypted!",
        "Watch out for Ssssss...",
    ];

    private static readonly string[] SpringZh =
    [
        "新春快乐，万事顺遂！",
        "恭喜发财，延迟归零！",
        "已挂上大红灯笼，请放心冲浪",
        "岁岁平安，连接常绿！",
        "红包拿来，丢包走开！",
    ];
    private static readonly string[] SpringEn =
    [
        "Happy Lunar New Year!",
        "Red lanterns hung, ping is low!",
        "Fortune & zero packet loss!",
        "Cheers to a smooth new year!",
        "May your routes be lucky!",
    ];

    private static readonly string[] MidAutumnZh =
    [
        "中秋快乐，月圆人团圆！",
        "五仁还是莲蓉？先连上再说",
        "玉兔正在帮你加速路由",
        "明月几时有，把 ping 问青天",
    ];
    private static readonly string[] MidAutumnEn =
    [
        "Happy Mid-Autumn Festival!",
        "Mooncakes & low latency!",
        "Jade Rabbit is routing packets!",
        "Full moon, full bandwidth!",
    ];

    private static readonly string[] DragonBoatZh =
    [
        "端午安康！甜咸粽皆宜",
        "龙舟划得比 TCP 握手还快",
        "艾草驱虫，顺便驱散 bug",
    ];
    private static readonly string[] DragonBoatEn =
    [
        "Happy Dragon Boat Festival!",
        "Rowing faster than TCP!",
        "Zongzi powered packets!",
    ];

    private static readonly string[] AprilFoolsZh =
    [
        "shodawsocks-go GUI!",
        "已升级为 9999 Gbps 量子隧道（骗你的）",
        "100% 没有 Bug！真的！",
        "今天的协议是：石头剪刀布",
        "Minceraft!",
    ];
    private static readonly string[] AprilFoolsEn =
    [
        "shodawsocks-go GUI!",
        "Now with 9999 Gbps quantum dust!",
        "100% bug-free! (Trust me)",
        "Also try Minecraft!",
        "Minceraft!",
    ];

    private static readonly string[] NewYearZh =
    [
        "新年快乐！Happy New Year!",
        "新的一年，配置永不出错",
        "新的一年，继续稳稳前行！",
        "放烟花！延迟全消！",
    ];
    private static readonly string[] NewYearEn =
    [
        "Happy New Year!",
        "Fresh year, clean configs!",
        "Fireworks & zero timeouts!",
        "Here's to fast routes!",
    ];

    private static readonly string[] SecretZh =
    [
        "哇！你挖到了钻石彩蛋！",
        "Ssssss... 别慌，只是打招呼",
        "Made with blocks & coffee!",
        "恭喜发现隐藏合成配方！",
        "shadoowscks-go GUI!",
        "你竟然连点了 5 下！",
    ];
    private static readonly string[] SecretEn =
    [
        "You mined a diamond egg!",
        "Ssssss... just saying hi!",
        "Made with blocks & coffee!",
        "Secret crafting recipe unlocked!",
        "shadoowscks-go GUI!",
        "Nice clicking skills!",
    ];

    public static IReadOnlyList<string> GetSplashes(SeasonalKind kind, bool isChinese) => kind switch
    {
        SeasonalKind.Christmas => isChinese ? ChristmasZh : ChristmasEn,
        SeasonalKind.Halloween => isChinese ? HalloweenZh : HalloweenEn,
        SeasonalKind.SpringFestival => isChinese ? SpringZh : SpringEn,
        SeasonalKind.MidAutumn => isChinese ? MidAutumnZh : MidAutumnEn,
        SeasonalKind.DragonBoat => isChinese ? DragonBoatZh : DragonBoatEn,
        SeasonalKind.AprilFools => isChinese ? AprilFoolsZh : AprilFoolsEn,
        SeasonalKind.NewYear => isChinese ? NewYearZh : NewYearEn,
        SeasonalKind.Secret => isChinese ? SecretZh : SecretEn,
        _ => [],
    };

    public static string PickSplash(SeasonalKind kind, bool isChinese, int index)
    {
        var list = GetSplashes(kind, isChinese);
        if (list.Count == 0)
            return "";
        var i = ((index % list.Count) + list.Count) % list.Count;
        return list[i];
    }

    public static string FormatTitleForEasterEgg(string baseTitle, SeasonalKind kind, int clickEggIndex)
    {
        // Classic Minecraft "Minceraft" tribute on April Fools or secret click egg.
        if (kind == SeasonalKind.AprilFools)
            return baseTitle.Replace("shadowsocks", "shodawsocks", StringComparison.OrdinalIgnoreCase);
        if (kind == SeasonalKind.Secret && clickEggIndex % 3 == 1)
            return baseTitle.Replace("shadowsocks", "shadoowscks", StringComparison.OrdinalIgnoreCase);
        return baseTitle;
    }
}
