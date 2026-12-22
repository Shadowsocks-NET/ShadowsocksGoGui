using System;
using System.Buffers;
using ShadowsocksGoGui.Localization;

namespace ShadowsocksGoGui.Services;

public enum CoreLogSeverity
{
    Info = 0,
    Gui = 1,
    Warn = 2,
    Error = 3,
}

public enum CoreLogFilterMode
{
    All = 0,
    WarnAndError = 1,
    ErrorOnly = 2,
}

public sealed record CoreLogEntry(string Text, CoreLogSeverity Severity, CoreLogHintMatch? Hint = null);

/// <summary>Classifies and filters stamped shadowsocks-go / GUI log lines.</summary>
public static class CoreLogFilter
{
    private static readonly SearchValues<string> ErrorTokens = SearchValues.Create(
    [
        "\terror\t", "\tfatal\t", "\tdpanic\t", "\tpanic\t",
        "\"level\":\"error\"", "\"level\":\"fatal\"", "\"level\":\"dpanic\"", "\"level\":\"panic\"",
        "\"level\": \"error\"", "\"level\": \"fatal\"", "\"level\": \"dpanic\"", "\"level\": \"panic\"",
        "level=error", "level=fatal",
    ], StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> WarnTokens = SearchValues.Create(
    [
        "\twarn\t", "\twarning\t",
        "\"level\":\"warn\"", "\"level\": \"warn\"",
        "level=warn",
    ], StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> GuiWarnTokens = SearchValues.Create(
    [
        "[gui] stop failed", "[gui] core crashed", "[gui] core exited unexpectedly",
    ], StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> JsonInfoDebugTokens = SearchValues.Create(
    [
        "\"level\":\"info\"", "\"level\":\"debug\"",
        "\"level\": \"info\"", "\"level\": \"debug\"",
    ], StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> FallbackInfoDebugTokens = SearchValues.Create(
    [
        "\tinfo\t", "\tdebug\t", "level=info", "level=debug",
    ], StringComparison.OrdinalIgnoreCase);

    public static CoreLogSeverity Classify(string line)
    {
        if (string.IsNullOrEmpty(line))
            return CoreLogSeverity.Info;

        var span = line.AsSpan();
        if (TryClassifyHeader(span, out var headerSeverity))
            return headerSeverity;

        if (span.ContainsAny(ErrorTokens))
            return CoreLogSeverity.Error;

        if (span.ContainsAny(WarnTokens))
            return CoreLogSeverity.Warn;

        if (span.Contains("[core] process exited (code ", StringComparison.OrdinalIgnoreCase) &&
            !span.Contains("[core] process exited (code 0)", StringComparison.OrdinalIgnoreCase))
        {
            return CoreLogSeverity.Error;
        }

        if (span.ContainsAny(GuiWarnTokens))
            return CoreLogSeverity.Warn;

        if (span.Contains("[gui] ", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("[core] ", StringComparison.OrdinalIgnoreCase))
            return CoreLogSeverity.Gui;

        return CoreLogSeverity.Info;
    }

    /// <summary>
    /// Returns true when the line explicitly carries an INFO or DEBUG level token from
    /// shadowsocks-go (zap console, JSON, slog text, or tint text), so normal traffic logs
    /// are not mistaken for diagnostic warnings.
    /// </summary>
    public static bool IsExplicitInfoOrDebug(string line)
    {
        if (string.IsNullOrEmpty(line))
            return false;

        var full = line.AsSpan();
        var span = StripGuiClockStamp(full);
        if (span.IsEmpty)
            return false;

        if (span[0] == '{')
            return span.ContainsAny(JsonInfoDebugTokens);

        if (TryReadCoreLevel(span, out var levelSeverity, out var isInfoOrDebug))
            return isInfoOrDebug && levelSeverity == CoreLogSeverity.Info;

        return span.ContainsAny(FallbackInfoDebugTokens);
    }

    public static bool Matches(CoreLogEntry entry, CoreLogFilterMode mode, string? query)
    {
        var levelOk = mode switch
        {
            CoreLogFilterMode.ErrorOnly => entry.Severity == CoreLogSeverity.Error,
            CoreLogFilterMode.WarnAndError => entry.Severity is CoreLogSeverity.Warn or CoreLogSeverity.Error,
            _ => true,
        };
        if (!levelOk)
            return false;

        if (string.IsNullOrWhiteSpace(query))
            return true;

        var trimmed = query.AsSpan().Trim();
        if (entry.Text.AsSpan().Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            return true;

        if (entry.Hint is { } hint)
        {
            if (Loc.T(hint.TitleKey).AsSpan().Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                Loc.T(hint.DetailKey).AsSpan().Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryClassifyHeader(ReadOnlySpan<char> line, out CoreLogSeverity severity)
    {
        var span = StripGuiClockStamp(line);
        if (span.IsEmpty)
        {
            severity = CoreLogSeverity.Info;
            return false;
        }

        if (span.StartsWith("[gui] ", StringComparison.OrdinalIgnoreCase) ||
            span.StartsWith("[core] ", StringComparison.OrdinalIgnoreCase))
        {
            severity = CoreLogSeverity.Info;
            return false;
        }

        if (span.StartsWith("Failed to build logger:", StringComparison.OrdinalIgnoreCase))
        {
            severity = CoreLogSeverity.Error;
            return true;
        }

        if (span[0] == '{')
        {
            severity = CoreLogSeverity.Info;
            return false;
        }

        if (TryReadCoreLevel(span, out severity, out _))
            return true;

        severity = CoreLogSeverity.Info;
        return false;
    }

    private static bool TryReadCoreLevel(ReadOnlySpan<char> span, out CoreLogSeverity severity, out bool isInfoOrDebug)
    {
        severity = CoreLogSeverity.Info;
        isInfoOrDebug = false;
        span = TrimLeadingSpaceOrTab(span);
        if (span.IsEmpty)
            return false;

        var first = ReadToken(ref span);
        if (first.IsEmpty)
            return false;

        if (TryMapLevelToken(first, out severity, out isInfoOrDebug))
            return true;

        if (LooksLikeDateToken(first))
        {
            var second = ReadToken(ref span);
            if (TryMapLevelToken(second, out severity, out isInfoOrDebug))
                return true;
            if (LooksLikeClockToken(second))
            {
                var third = ReadToken(ref span);
                if (TryMapLevelToken(third, out severity, out isInfoOrDebug))
                    return true;
            }
            return false;
        }

        if (IsShortMonth(first))
        {
            var day = ReadToken(ref span);
            var clock = ReadToken(ref span);
            if (LooksLikeDayOfMonth(day) && LooksLikeClockToken(clock))
            {
                var fourth = ReadToken(ref span);
                if (TryMapLevelToken(fourth, out severity, out isInfoOrDebug))
                    return true;
            }
        }

        return false;
    }

    private static ReadOnlySpan<char> StripGuiClockStamp(ReadOnlySpan<char> span) =>
        span.Length >= 9 &&
        char.IsAsciiDigit(span[0]) && char.IsAsciiDigit(span[1]) &&
        span[2] == ':' &&
        char.IsAsciiDigit(span[3]) && char.IsAsciiDigit(span[4]) &&
        span[5] == ':' &&
        char.IsAsciiDigit(span[6]) && char.IsAsciiDigit(span[7]) &&
        span[8] == ' '
            ? span.Slice(9)
            : span;

    private static ReadOnlySpan<char> TrimLeadingSpaceOrTab(ReadOnlySpan<char> span)
    {
        var i = 0;
        while (i < span.Length && span[i] is ' ' or '\t')
            i++;
        return span.Slice(i);
    }

    private static ReadOnlySpan<char> ReadToken(ref ReadOnlySpan<char> span)
    {
        span = TrimLeadingSpaceOrTab(span);
        if (span.IsEmpty)
            return default;
        var i = span.IndexOfAny(' ', '\t');
        if (i < 0)
        {
            var tok = span;
            span = default;
            return tok;
        }
        var token = span.Slice(0, i);
        span = span.Slice(i);
        return token;
    }

    private static bool LooksLikeDateToken(ReadOnlySpan<char> token) =>
        token.Length >= 10 &&
        char.IsAsciiDigit(token[0]) && char.IsAsciiDigit(token[1]) &&
        char.IsAsciiDigit(token[2]) && char.IsAsciiDigit(token[3]) &&
        token[4] is '-' or '/';

    private static bool LooksLikeClockToken(ReadOnlySpan<char> token) =>
        token.Length >= 8 &&
        char.IsAsciiDigit(token[0]) && char.IsAsciiDigit(token[1]) &&
        token[2] == ':' &&
        char.IsAsciiDigit(token[3]) && char.IsAsciiDigit(token[4]) &&
        token[5] == ':' &&
        char.IsAsciiDigit(token[6]) && char.IsAsciiDigit(token[7]);

    private static bool LooksLikeDayOfMonth(ReadOnlySpan<char> token) =>
        token.Length is 1 or 2 &&
        char.IsAsciiDigit(token[0]) &&
        (token.Length == 1 || char.IsAsciiDigit(token[1]));

    private static bool IsShortMonth(ReadOnlySpan<char> token) => token is
        "Jan" or "Feb" or "Mar" or "Apr" or "May" or "Jun" or
        "Jul" or "Aug" or "Sep" or "Oct" or "Nov" or "Dec";

    private static bool TryMapLevelToken(ReadOnlySpan<char> token, out CoreLogSeverity severity, out bool isInfoOrDebug)
    {
        isInfoOrDebug = false;
        if (token.Length is < 3 or > 7)
        {
            severity = CoreLogSeverity.Info;
            return false;
        }

        if (token.Equals("ERROR", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("ERR", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("FATAL", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("DPANIC", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("PANIC", StringComparison.OrdinalIgnoreCase))
        {
            severity = CoreLogSeverity.Error;
            return true;
        }

        if (token.Equals("WARN", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("WARNING", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("WRN", StringComparison.OrdinalIgnoreCase))
        {
            severity = CoreLogSeverity.Warn;
            return true;
        }

        if (token.Equals("INFO", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("INF", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("DEBUG", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("DBG", StringComparison.OrdinalIgnoreCase))
        {
            severity = CoreLogSeverity.Info;
            isInfoOrDebug = true;
            return true;
        }

        severity = CoreLogSeverity.Info;
        return false;
    }
}
