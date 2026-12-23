using System;
using System.Text.Json;
using ShadowsocksGoGui.Services;
using Xunit;

namespace ShadowsocksGoGui.Tests;

public class SeasonalThemeTests
{
    [Theory]
    [InlineData(2026, 12, 23, SeasonalKind.None)]
    [InlineData(2026, 12, 24, SeasonalKind.Christmas)]
    [InlineData(2026, 12, 25, SeasonalKind.Christmas)]
    [InlineData(2026, 12, 26, SeasonalKind.Christmas)]
    [InlineData(2026, 12, 27, SeasonalKind.None)]
    [InlineData(2026, 10, 30, SeasonalKind.None)]
    [InlineData(2026, 10, 31, SeasonalKind.Halloween)]
    [InlineData(2026, 11, 1, SeasonalKind.None)]
    [InlineData(2026, 4, 1, SeasonalKind.AprilFools)]
    [InlineData(2026, 1, 1, SeasonalKind.NewYear)]
    public void ResolveByDate_MatchesGregorianFestivals(int year, int month, int day, SeasonalKind expected)
    {
        var actual = SeasonalTheme.ResolveByDate(new DateTime(year, month, day));
        Assert.Equal(expected, actual);
    }

    [Theory]
    // 2025: 除夕 Jan 28, 春节 Jan 29, 元宵 Feb 12
    [InlineData(2025, 1, 27, SeasonalKind.None)]
    [InlineData(2025, 1, 28, SeasonalKind.SpringFestival)]
    [InlineData(2025, 1, 29, SeasonalKind.SpringFestival)]
    [InlineData(2025, 2, 12, SeasonalKind.SpringFestival)]
    [InlineData(2025, 2, 13, SeasonalKind.None)]
    // 2026: 除夕 Feb 16, 春节 Feb 17, 元宵 Mar 3
    [InlineData(2026, 2, 15, SeasonalKind.None)]
    [InlineData(2026, 2, 16, SeasonalKind.SpringFestival)]
    [InlineData(2026, 2, 17, SeasonalKind.SpringFestival)]
    [InlineData(2026, 3, 3, SeasonalKind.SpringFestival)]
    [InlineData(2026, 3, 4, SeasonalKind.None)]
    // 2027: 除夕 Feb 5, 春节 Feb 6, 元宵 Feb 20
    [InlineData(2027, 2, 4, SeasonalKind.None)]
    [InlineData(2027, 2, 5, SeasonalKind.SpringFestival)]
    [InlineData(2027, 2, 6, SeasonalKind.SpringFestival)]
    [InlineData(2027, 2, 20, SeasonalKind.SpringFestival)]
    [InlineData(2027, 2, 21, SeasonalKind.None)]
    public void ResolveByDate_MatchesSpringFestivalAcrossYears(int year, int month, int day, SeasonalKind expected)
    {
        var actual = SeasonalTheme.ResolveByDate(new DateTime(year, month, day));
        Assert.Equal(expected, actual);
    }

    [Theory]
    // 2025 had a leap 6th lunar month; Mid-Autumn (8/15) was Oct 6, 2025
    [InlineData(2025, 10, 6, SeasonalKind.MidAutumn)]
    // 2026 Dragon Boat (5/5) is Jun 19, Mid-Autumn (8/15) is Sep 25
    [InlineData(2026, 6, 19, SeasonalKind.DragonBoat)]
    [InlineData(2026, 9, 25, SeasonalKind.MidAutumn)]
    public void ResolveByDate_MatchesTraditionalLunarFestivals(int year, int month, int day, SeasonalKind expected)
    {
        var actual = SeasonalTheme.ResolveByDate(new DateTime(year, month, day));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Resolve_RespectsSettingOverridesAndUnknownFallback()
    {
        var christmas = new DateTime(2026, 12, 25);
        var plain = new DateTime(2026, 7, 15);

        Assert.Equal(SeasonalKind.None, SeasonalTheme.Resolve(christmas, SeasonalTheme.ModeOff));
        Assert.Equal(SeasonalKind.Christmas, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeChristmas));
        Assert.Equal(SeasonalKind.Halloween, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeHalloween));
        Assert.Equal(SeasonalKind.SpringFestival, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeSpring));
        Assert.Equal(SeasonalKind.MidAutumn, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeMidAutumn));
        Assert.Equal(SeasonalKind.DragonBoat, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeDragonBoat));
        Assert.Equal(SeasonalKind.AprilFools, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeAprilFools));
        Assert.Equal(SeasonalKind.NewYear, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeNewYear));
        Assert.Equal(SeasonalKind.Christmas, SeasonalTheme.Resolve(christmas, "unknown-mode"));
        Assert.Equal(SeasonalKind.None, SeasonalTheme.Resolve(plain, SeasonalTheme.ModeAuto));
    }

    [Fact]
    public void AllActiveFestivals_HaveSplashesInBothLanguagesAndPalettes()
    {
        SeasonalKind[] kinds =
        [
            SeasonalKind.NewYear,
            SeasonalKind.SpringFestival,
            SeasonalKind.AprilFools,
            SeasonalKind.DragonBoat,
            SeasonalKind.MidAutumn,
            SeasonalKind.Halloween,
            SeasonalKind.Christmas,
            SeasonalKind.Secret,
        ];

        foreach (var kind in kinds)
        {
            Assert.NotEmpty(SeasonalTheme.GetSplashes(kind, isChinese: true));
            Assert.NotEmpty(SeasonalTheme.GetSplashes(kind, isChinese: false));
            Assert.NotEmpty(SeasonalTheme.PickSplash(kind, isChinese: true, index: 7));
            Assert.NotEmpty(SeasonalTheme.PickSplash(kind, isChinese: false, index: -1));
            Assert.NotEmpty(SeasonalTheme.GetPalette(kind).ParticleColors);
            Assert.NotEmpty(SeasonalTheme.NameKey(kind));
        }
    }

    [Fact]
    public void FormatTitleForEasterEgg_OnlyTransformsAprilFoolsAndSecretVariant()
    {
        const string title = "shadowsocks-go GUI";
        Assert.Equal("shodawsocks-go GUI", SeasonalTheme.FormatTitleForEasterEgg(title, SeasonalKind.AprilFools, 0));
        Assert.Equal("shadoowscks-go GUI", SeasonalTheme.FormatTitleForEasterEgg(title, SeasonalKind.Secret, 1));
        Assert.Equal(title, SeasonalTheme.FormatTitleForEasterEgg(title, SeasonalKind.Secret, 0));
        Assert.Equal(title, SeasonalTheme.FormatTitleForEasterEgg(title, SeasonalKind.Christmas, 0));
        Assert.Equal(title, SeasonalTheme.FormatTitleForEasterEgg(title, SeasonalKind.None, 0));
    }

    [Fact]
    public void TryGetLunarMonthDay_HandlesOutOfRangeSafely()
    {
        Assert.False(SeasonalTheme.TryGetLunarMonthDay(new DateTime(1800, 1, 1), out _, out _, out _));
        Assert.False(SeasonalTheme.TryGetLunarMonthDay(new DateTime(2200, 1, 1), out _, out _, out _));
    }

    [Fact]
    public void AppSettings_RoundTripsSeasonalEasterEggWithSourceGenJson()
    {
        var original = new AppSettings { SeasonalEasterEgg = SeasonalTheme.ModeSpring };
        var json = JsonSerializer.Serialize(original, AppJsonContext.Indented.AppSettings);
        var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Indented.AppSettings);

        Assert.NotNull(loaded);
        Assert.Equal(SeasonalTheme.ModeSpring, loaded.SeasonalEasterEgg);
    }

    [Fact]
    public void SeasonalIconFactory_CreatesValid64x64PngForEveryActiveSeason()
    {
        Assert.Null(ShadowsocksGoGui.Ui.SeasonalIconFactory.CreatePngBytes(SeasonalKind.None));

        SeasonalKind[] kinds =
        [
            SeasonalKind.NewYear,
            SeasonalKind.SpringFestival,
            SeasonalKind.AprilFools,
            SeasonalKind.DragonBoat,
            SeasonalKind.MidAutumn,
            SeasonalKind.Halloween,
            SeasonalKind.Christmas,
            SeasonalKind.Secret,
        ];

        byte[] expectedSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        foreach (var kind in kinds)
        {
            var png = ShadowsocksGoGui.Ui.SeasonalIconFactory.CreatePngBytes(kind);
            Assert.NotNull(png);
            Assert.True(png.Length > 64);
            Assert.Equal(expectedSignature, png[..8]);
            Assert.Equal(64, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
            Assert.Equal(64, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        }
    }
}
