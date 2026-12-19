using System;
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
    public static CoreLogSeverity Classify(string line)
    {
        if (string.IsNullOrEmpty(line))
            return CoreLogSeverity.Info;

        if (TryClassifyHeader(line.AsSpan(), out var headerSeverity))
            return headerSeverity;

        if (ContainsToken(line, "\terror\t") ||
            ContainsToken(line, "\tfatal\t") ||
            ContainsToken(line, "\tdpanic\t") ||
            ContainsToken(line, "\tpanic\t") ||
            ContainsToken(line, "\"level\":\"error\"") ||
            ContainsToken(line, "\"level\":\"fatal\"") ||
            ContainsToken(line, "\"level\":\"dpanic\"") ||
            ContainsToken(line, "\"level\":\"panic\"") ||
            ContainsToken(line, "\"level\": \"error\"") ||
            ContainsToken(line, "\"level\": \"fatal\"") ||
            ContainsToken(line, "\"level\": \"dpanic\"") ||
            ContainsToken(line, "\"level\": \"panic\"") ||
            ContainsToken(line, "level=error") ||
            ContainsToken(line, "level=fatal"))
        {
            return CoreLogSeverity.Error;
        }

        if (ContainsToken(line, "\twarn\t") ||
            ContainsToken(line, "\twarning\t") ||
            ContainsToken(line, "\"level\":\"warn\"") ||
            ContainsToken(line, "\"level\": \"warn\"") ||
            ContainsToken(line, "level=warn"))
        {
            return CoreLogSeverity.Warn;
        }

        if (ContainsToken(line, "[core] process exited (code ") &&
            !ContainsToken(line, "[core] process exited (code 0)"))
        {
            return CoreLogSeverity.Error;
        }

        if (ContainsToken(line, "[gui] stop failed") ||
            ContainsToken(line, "[gui] core crashed") ||
            ContainsToken(line, "[gui] core exited unexpectedly"))
        {
            return CoreLogSeverity.Warn;
        }

        if (ContainsToken(line, "[gui] ") || ContainsToken(line, "[core] "))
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

        var span = StripGuiClockStamp(line.AsSpan());
        if (span.IsEmpty)
            return false;

        if (span[0] == '{')
        {
            return ContainsToken(line, "\"level\":\"info\"") ||
                   ContainsToken(line, "\"level\":\"debug\"") ||
                   ContainsToken(line, "\"level\": \"info\"") ||
                   ContainsToken(line, "\"level\": \"debug\"");
        }

        if (TryReadCoreLevel(span, out var levelSeverity, out var isInfoOrDebug))
            return isInfoOrDebug && levelSeverity == CoreLogSeverity.Info;

        return ContainsToken(line, "\tinfo\t") ||
               ContainsToken(line, "\tdebug\t") ||
               ContainsToken(line, "level=info") ||
               ContainsToken(line, "level=debug");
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

        var trimmed = query.Trim();
        if (entry.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            return true;

        if (entry.Hint is { } hint)
        {
            if (Loc.T(hint.TitleKey).Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                Loc.T(hint.DetailKey).Contains(trimmed, StringComparison.OrdinalIgnoreCase))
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

        // GUI / wrapper lifecycle lines are handled by their explicit prefixes.
        if (span.StartsWith("[gui] ", StringComparison.OrdinalIgnoreCase) ||
            span.StartsWith("[core] ", StringComparison.OrdinalIgnoreCase))
        {
            severity = CoreLogSeverity.Info;
            return false;
        }

        // Direct stderr error printed before zap logger initialization in shadowsocks-go main.go.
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

    /// <summary>
    /// Extracts the log level from shadowsocks-go console formats:
    /// <list type="bullet">
    /// <item>v1.15.x zap console: <c>2026-08-31T09:36:13.123+0800 WARN message ...</c> (space or tab separated)</item>
    /// <item>v1.15.x zap console-notime/systemd: <c>WARN message ...</c></item>
    /// <item>tslog / tint text: <c>Aug 31 09:36:13.123 WRN message ...</c></item>
    /// </list>
    /// </summary>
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

        // Format without timestamp: "WARN message..."
        if (TryMapLevelToken(first, out severity, out isInfoOrDebug))
            return true;

        // ISO-8601 / RFC3339 timestamp: "2026-08-31T09:36:13.123+0800 WARN ..."
        // or space-separated date+time: "2026-08-31 09:36:13.123 WARN ..."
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

        // tint StampMilli format: "Aug 31 09:36:13.123 WRN ..."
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

    private static ReadOnlySpan<char> StripGuiClockStamp(ReadOnlySpan<char> span)
    {
        if (span.Length >= 9 &&
            char.IsAsciiDigit(span[0]) && char.IsAsciiDigit(span[1]) &&
            span[2] == ':' &&
            char.IsAsciiDigit(span[3]) && char.IsAsciiDigit(span[4]) &&
            span[5] == ':' &&
            char.IsAsciiDigit(span[6]) && char.IsAsciiDigit(span[7]) &&
            span[8] == ' ')
        {
            return span.Slice(9);
        }
        return span;
    }

    private static ReadOnlySpan<char> TrimLeadingSpaceOrTab(ReadOnlySpan<char> span)
    {
        var i = 0;
        while (i < span.Length && (span[i] == ' ' || span[i] == '\t'))
            i++;
        return span.Slice(i);
    }

    private static ReadOnlySpan<char> ReadToken(ref ReadOnlySpan<char> span)
    {
        span = TrimLeadingSpaceOrTab(span);
        if (span.IsEmpty)
            return default;
        var i = 0;
        while (i < span.Length && span[i] != ' ' && span[i] != '\t')
            i++;
        var token = span.Slice(0, i);
        span = span.Slice(i);
        return token;
    }

    private static bool LooksLikeDateToken(ReadOnlySpan<char> token) =>
        token.Length >= 10 &&
        char.IsAsciiDigit(token[0]) && char.IsAsciiDigit(token[1]) &&
        char.IsAsciiDigit(token[2]) && char.IsAsciiDigit(token[3]) &&
        (token[4] == '-' || token[4] == '/');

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

    private static bool IsShortMonth(ReadOnlySpan<char> token) =>
        token.Length == 3 &&
        (token.Equals("Jan", StringComparison.Ordinal) ||
         token.Equals("Feb", StringComparison.Ordinal) ||
         token.Equals("Mar", StringComparison.Ordinal) ||
         token.Equals("Apr", StringComparison.Ordinal) ||
         token.Equals("May", StringComparison.Ordinal) ||
         token.Equals("Jun", StringComparison.Ordinal) ||
         token.Equals("Jul", StringComparison.Ordinal) ||
         token.Equals("Aug", StringComparison.Ordinal) ||
         token.Equals("Sep", StringComparison.Ordinal) ||
         token.Equals("Oct", StringComparison.Ordinal) ||
         token.Equals("Nov", StringComparison.Ordinal) ||
         token.Equals("Dec", StringComparison.Ordinal));

    private static bool TryMapLevelToken(ReadOnlySpan<char> token, out CoreLogSeverity severity, out bool isInfoOrDebug)
    {
        isInfoOrDebug = false;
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

    private static bool ContainsToken(string line, string token) =>
        line.Contains(token, StringComparison.OrdinalIgnoreCase);
}
