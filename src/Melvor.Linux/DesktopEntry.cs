namespace Melvor.Linux;

/// <summary>
/// The app's menu entry (~/.local/share/applications) and icon (~/.local/share/icons/hicolor). A Linux binary carries no
/// icon of its own: menus, file managers and, on Wayland, the taskbar find it through a .desktop file whose name matches
/// the window's app id (GTK: the program name, <see cref="AppId"/>).
/// </summary>
internal static class DesktopEntry
{
    public const string AppId = "MelvorIIForeman";

    private static string DataHome =>
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x && Path.IsPathRooted(x) ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    public static string EntryPath => Path.Combine(DataHome, "applications", AppId + ".desktop");
    private static string IconPath => Path.Combine(DataHome, "icons", "hicolor", "256x256", "apps", AppId + ".png");

    /// <summary>
    /// Writes (or rewrites, when the app moved) the menu entry and icon for <paramref name="exe"/>. Best effort: a
    /// read-only home just means no menu entry.
    /// </summary>
    public static void Install(string exe)
    {
        try
        {
            string text = Text(exe);
            bool iconMissing = !File.Exists(IconPath);
            if (!iconMissing && File.Exists(EntryPath) && File.ReadAllText(EntryPath) == text) return;
            using (var png = typeof(DesktopEntry).Assembly.GetManifestResourceStream("app.png"))
            {
                if (png is null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(IconPath)!);
                using var f = File.Create(IconPath);
                png.CopyTo(f);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(EntryPath)!);
            File.WriteAllText(EntryPath, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No menu entry; the app runs the same.
        }
    }

    /// <summary>Removes the menu entry and icon (--remove-menu-entry).</summary>
    public static void Remove()
    {
        foreach (string p in new[] { EntryPath, IconPath })
            try { File.Delete(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The menu entry for <paramref name="exe"/>. Icon is the installed file's full path, not the theme name: GNOME
    /// Shell scans ~/.local/share/icons only at login (and on changes to the theme folder itself), so a name-only icon
    /// installed mid-session shows as a generic one until the next login.
    /// </summary>
    public static string Text(string exe) => $"""
        [Desktop Entry]
        Type=Application
        Name=Melvor II Foreman
        Comment=Calculators, planner and combat simulator for Melvor Idle 2
        Exec={Quote(exe)}
        Icon={IconPath}
        StartupWMClass={AppId}
        Categories=Game;
        Terminal=false

        """;

    /// <summary>Exec quoting (Desktop Entry spec): double quotes, with ", `, $ and \ escaped.</summary>
    private static string Quote(string path) =>
        path.IndexOfAny([' ', '"', '\'', '\\', '`', '$', '\t']) < 0 ? path
            : "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$") + "\"";
}
