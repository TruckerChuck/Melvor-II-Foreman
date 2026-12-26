using System;
using System.IO;

namespace ForemanQueue;

/// <summary>A short plain log in Melvor II Foreman's own folder (the last start only).</summary>
internal static class Log
{
    public static string? File;

    public static void Write(string line)
    {
        try { if (File is { } f) System.IO.File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
