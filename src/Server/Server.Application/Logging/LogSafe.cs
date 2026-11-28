namespace Server.Application.Logging;

/// <summary>Makes a value that came from a request safe to write to a log: it cannot start a forged log line.</summary>
public static class LogSafe
{
    public static string Value(string? value) =>
        value == null ? "" : value.Replace("\r", "").Replace("\n", "");
}
