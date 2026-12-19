using System;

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

public sealed record CoreLogEntry(string Text, CoreLogSeverity Severity);

/// <summary>Classifies and filters stamped shadowsocks-go / GUI log lines.</summary>
public static class CoreLogFilter
{
    public static CoreLogSeverity Classify(string line)
    {
        if (string.IsNullOrEmpty(line))
            return CoreLogSeverity.Info;

        if (ContainsToken(line, "\terror\t") ||
            ContainsToken(line, "\tfatal\t") ||
            ContainsToken(line, "\tdpanic\t") ||
            ContainsToken(line, "\tpanic\t") ||
            ContainsToken(line, "\"level\":\"error\"") ||
            ContainsToken(line, "\"level\":\"fatal\"") ||
            ContainsToken(line, "\"level\":\"dpanic\"") ||
            ContainsToken(line, "\"level\":\"panic\"") ||
            ContainsToken(line, "level=error") ||
            ContainsToken(line, "level=fatal"))
        {
            return CoreLogSeverity.Error;
        }

        if (ContainsToken(line, "\twarn\t") ||
            ContainsToken(line, "\twarning\t") ||
            ContainsToken(line, "\"level\":\"warn\"") ||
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

        return entry.Text.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsToken(string line, string token) =>
        line.Contains(token, StringComparison.OrdinalIgnoreCase);
}
