using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ShadowsocksGoGui.Services;

namespace ShadowsocksGoGui.Ui;

/// <summary>
/// Single source of truth for the 12x12 Minecraft-style seasonal pixel-art grids and colors,
/// shared by the header vector icon, window/taskbar icon, and system tray icon.
/// </summary>
internal static class SeasonalPixelArt
{
    public const int GridSize = 12;

    private static readonly string[] ChristmasGrid =
    [
        "....y..y....",
        "...yyyyyy...",
        ".dddddddddd.",
        ".drrryyrrrd.",
        ".drRryyRrrd.",
        ".ddddyydddd.",
        ".drrryyrrrd.",
        ".drRryyRrrd.",
        ".drRryyRrrd.",
        ".drRryyRrrd.",
        ".drrryyrrrd.",
        ".dddddddddd.",
    ];

    private static readonly string[] HalloweenGrid =
    [
        ".....gg.....",
        "....ggg.....",
        "..oooooooo..",
        ".oOooooooOo.",
        ".oOyyoooyOo.",
        ".oOyyoooyOo.",
        ".oOooooooOo.",
        ".oOyoyoyyOo.",
        ".oOoyoyoyOo.",
        ".oOooooooOo.",
        "..oooooooo..",
        "...dddddd...",
    ];

    private static readonly string[] SpringGrid =
    [
        "....yyyy....",
        ".....yy.....",
        "...yyyyyy...",
        "..rrRrrRrr..",
        ".rrRrrrrRrr.",
        ".rRrrYYrrRr.",
        ".rRrrYYrrRr.",
        ".rrRrrrrRrr.",
        "..rrRrrRrr..",
        "...yyyyyy...",
        "....y..y....",
        "....Y..Y....",
    ];

    private static readonly string[] MidAutumnGrid =
    [
        "w...........",
        "...yyyyyy...",
        "..yYYYYYYy..",
        ".yYYyYYYYYy.",
        ".yYYYYYYyYy.",
        ".yYYYYYYYYy.",
        ".yYYYYYYYYy.",
        ".yYyYYYYYYy.",
        ".yYYYYYYYYy.",
        "..yYYYYYYy..",
        "...yyyyyy...",
        "..........w.",
    ];

    private static readonly string[] DragonBoatGrid =
    [
        ".....gg.....",
        "....gGGg....",
        "....gGGg....",
        "...gGggGg...",
        "...gGygGg...",
        "..gGyyyyGg..",
        "..gGGggGGg..",
        ".gGggGGggGg.",
        ".gGGggggGGg.",
        ".gGggggggGg.",
        "..gggggggg..",
        "............",
    ];

    private static readonly string[] AprilFoolsGrid =
    [
        ".gggggggggg.",
        ".gGGggGGggg.",
        ".ggddggddgg.",
        ".ggddggddgg.",
        ".ggggddgggg.",
        ".gggddddggg.",
        ".gggddddggg.",
        ".gggdggdggg.",
        ".gGGggggGGg.",
        ".ggggGGgggg.",
        ".gggggggggg.",
        "............",
    ];

    private static readonly string[] NewYearGrid =
    [
        ".....y......",
        ".m...y...b..",
        "..m..w..b...",
        "...g.y.y....",
        "....ywY.....",
        ".yywwWwwyy..",
        "....Ywy.....",
        "...y.y.g....",
        "..b..w..m...",
        ".b...y...m..",
        ".....y......",
        "............",
    ];

    private static readonly string[] SecretGrid =
    [
        "....dddd....",
        "...dccccd...",
        "..dcwCCCcd..",
        ".dcwCCCCCcd.",
        ".dcCCCCBCcd.",
        ".dcCCCBBBcd.",
        "..dcCBBBcd..",
        "...dcBBcd...",
        "....dccd....",
        ".....dd.....",
        "............",
        "............",
    ];

    private static readonly Dictionary<char, Color> ChristmasColors = new()
    {
        ['d'] = Color.Parse("#7F1D1D"),
        ['r'] = Color.Parse("#DC2626"),
        ['R'] = Color.Parse("#EF4444"),
        ['y'] = Color.Parse("#FACC15"),
    };

    private static readonly Dictionary<char, Color> HalloweenColors = new()
    {
        ['g'] = Color.Parse("#15803D"),
        ['o'] = Color.Parse("#EA580C"),
        ['O'] = Color.Parse("#FB923C"),
        ['y'] = Color.Parse("#FDE047"),
        ['d'] = Color.Parse("#9A3412"),
    };

    private static readonly Dictionary<char, Color> SpringColors = new()
    {
        ['r'] = Color.Parse("#DC2626"),
        ['R'] = Color.Parse("#EF4444"),
        ['y'] = Color.Parse("#D97706"),
        ['Y'] = Color.Parse("#FACC15"),
    };

    private static readonly Dictionary<char, Color> MidAutumnColors = new()
    {
        ['y'] = Color.Parse("#F59E0B"),
        ['Y'] = Color.Parse("#FEF08A"),
        ['w'] = Color.Parse("#FFFFFF"),
    };

    private static readonly Dictionary<char, Color> DragonBoatColors = new()
    {
        ['g'] = Color.Parse("#047857"),
        ['G'] = Color.Parse("#34D399"),
        ['y'] = Color.Parse("#FACC15"),
    };

    private static readonly Dictionary<char, Color> AprilFoolsColors = new()
    {
        ['g'] = Color.Parse("#16A34A"),
        ['G'] = Color.Parse("#4ADE80"),
        ['d'] = Color.Parse("#14532D"),
    };

    private static readonly Dictionary<char, Color> NewYearColors = new()
    {
        ['y'] = Color.Parse("#FACC15"),
        ['Y'] = Color.Parse("#F59E0B"),
        ['w'] = Color.Parse("#FFFFFF"),
        ['W'] = Color.Parse("#FEF08A"),
        ['m'] = Color.Parse("#EC4899"),
        ['b'] = Color.Parse("#38BDF8"),
        ['g'] = Color.Parse("#4ADE80"),
    };

    private static readonly Dictionary<char, Color> SecretColors = new()
    {
        ['d'] = Color.Parse("#0E7490"),
        ['c'] = Color.Parse("#06B6D4"),
        ['C'] = Color.Parse("#22D3EE"),
        ['B'] = Color.Parse("#67E8F9"),
        ['w'] = Color.Parse("#ECFEFF"),
    };

    private static readonly Dictionary<char, IBrush> ChristmasBrushes = ToBrushes(ChristmasColors);
    private static readonly Dictionary<char, IBrush> HalloweenBrushes = ToBrushes(HalloweenColors);
    private static readonly Dictionary<char, IBrush> SpringBrushes = ToBrushes(SpringColors);
    private static readonly Dictionary<char, IBrush> MidAutumnBrushes = ToBrushes(MidAutumnColors);
    private static readonly Dictionary<char, IBrush> DragonBoatBrushes = ToBrushes(DragonBoatColors);
    private static readonly Dictionary<char, IBrush> AprilFoolsBrushes = ToBrushes(AprilFoolsColors);
    private static readonly Dictionary<char, IBrush> NewYearBrushes = ToBrushes(NewYearColors);
    private static readonly Dictionary<char, IBrush> SecretBrushes = ToBrushes(SecretColors);

    public static (string[]? Grid, Dictionary<char, Color>? Colors) GetColors(SeasonalKind kind) => kind switch
    {
        SeasonalKind.Christmas => (ChristmasGrid, ChristmasColors),
        SeasonalKind.Halloween => (HalloweenGrid, HalloweenColors),
        SeasonalKind.SpringFestival => (SpringGrid, SpringColors),
        SeasonalKind.MidAutumn => (MidAutumnGrid, MidAutumnColors),
        SeasonalKind.DragonBoat => (DragonBoatGrid, DragonBoatColors),
        SeasonalKind.AprilFools => (AprilFoolsGrid, AprilFoolsColors),
        SeasonalKind.NewYear => (NewYearGrid, NewYearColors),
        SeasonalKind.Secret => (SecretGrid, SecretColors),
        _ => (null, null),
    };

    public static (string[]? Grid, Dictionary<char, IBrush>? Brushes) GetBrushes(SeasonalKind kind) => kind switch
    {
        SeasonalKind.Christmas => (ChristmasGrid, ChristmasBrushes),
        SeasonalKind.Halloween => (HalloweenGrid, HalloweenBrushes),
        SeasonalKind.SpringFestival => (SpringGrid, SpringBrushes),
        SeasonalKind.MidAutumn => (MidAutumnGrid, MidAutumnBrushes),
        SeasonalKind.DragonBoat => (DragonBoatGrid, DragonBoatBrushes),
        SeasonalKind.AprilFools => (AprilFoolsGrid, AprilFoolsBrushes),
        SeasonalKind.NewYear => (NewYearGrid, NewYearBrushes),
        SeasonalKind.Secret => (SecretGrid, SecretBrushes),
        _ => (null, null),
    };

    private static Dictionary<char, IBrush> ToBrushes(Dictionary<char, Color> colors)
    {
        var map = new Dictionary<char, IBrush>(colors.Count);
        foreach (var (ch, color) in colors)
            map[ch] = new ImmutableSolidColorBrush(color);
        return map;
    }
}

/// <summary>
/// Generates crisp RGBA PNG WindowIcons from <see cref="SeasonalPixelArt"/> in pure managed code
/// (zero extra image assets, zero reflection, trim- and Native AOT-safe).
/// </summary>
internal static class SeasonalIconFactory
{
    private static readonly uint[] CrcTable = BuildCrcTable();
    private static readonly Dictionary<SeasonalKind, WindowIcon> Cache = new();

    public static WindowIcon? GetWindowIcon(SeasonalKind kind)
    {
        if (kind == SeasonalKind.None)
            return null;
        if (Cache.TryGetValue(kind, out var cached))
            return cached;

        var png = CreatePngBytes(kind);
        if (png is null)
            return null;

        using var ms = new MemoryStream(png, writable: false);
        var icon = new WindowIcon(ms);
        Cache[kind] = icon;
        return icon;
    }

    internal static byte[]? CreatePngBytes(SeasonalKind kind, int scale = 5, int padding = 2)
    {
        var (grid, colors) = SeasonalPixelArt.GetColors(kind);
        if (grid is null || colors is null)
            return null;

        var size = SeasonalPixelArt.GridSize * scale + padding * 2;
        var stride = 1 + size * 4;
        var raw = new byte[stride * size];

        for (var gy = 0; gy < grid.Length && gy < SeasonalPixelArt.GridSize; gy++)
        {
            var row = grid[gy];
            var len = Math.Min(row.Length, SeasonalPixelArt.GridSize);
            for (var gx = 0; gx < len; gx++)
            {
                var ch = row[gx];
                if (ch is '.' or ' ' || !colors.TryGetValue(ch, out var color))
                    continue;

                var startY = padding + gy * scale;
                var startX = padding + gx * scale;
                for (var dy = 0; dy < scale; dy++)
                {
                    var rowOffset = (startY + dy) * stride + 1;
                    for (var dx = 0; dx < scale; dx++)
                    {
                        var offset = rowOffset + (startX + dx) * 4;
                        raw[offset] = color.R;
                        raw[offset + 1] = color.G;
                        raw[offset + 2] = color.B;
                        raw[offset + 3] = color.A;
                    }
                }
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);
        var idat = compressed.ToArray();

        using var output = new MemoryStream();
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        output.Write(signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(0, 4), size);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), size);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);
        WriteChunk(output, "IDAT"u8, idat);
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        output.Write(lenBytes);
        output.Write(type);
        output.Write(data);

        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        BinaryPrimitives.WriteUInt32BigEndian(lenBytes, ~crc);
        output.Write(lenBytes);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
