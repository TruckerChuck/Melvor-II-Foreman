using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.Extensions.FileProviders;

namespace Melvor.Host;

/// <summary>Startup pieces shared by the desktop apps (Windows WebView2, Linux WebKitGTK).</summary>
public static class AppStartup
{
    /// <summary>Passed to the new process by a restart: wait for the port like after an update.</summary>
    public const string RestartFlag = "--restart";

    /// <summary>
    /// The same port on every launch when it's free: the page's origin (http://127.0.0.1:port) is what the webview keys
    /// its localStorage by, so a new port each launch would forget the Planner's goals, the theme and every other UI setting.
    /// </summary>
    public const int PreferredPort = 51770;

    /// <summary>How long a start waits for <see cref="PreferredPort"/>: an app that was just closed, or restarts, still holds it.</summary>
    public static readonly TimeSpan PortWait = TimeSpan.FromSeconds(5);

    /// <summary>What a second window says instead of opening: on a port of its own it would know none of your goals.</summary>
    public const string AlreadyOpen = "Melvor II Foreman is already open.";

    /// <summary>Passed to the new version an update starts: it waits for the old one's port, as on a restart.</summary>
    public const string AfterUpdateFlag = "--after-update";

    /// <summary>
    /// <see cref="PreferredPort"/>, waiting up to <paramref name="wait"/> for it; else, when another program has it, the next one: the same one every
    /// time too. Any free port is the last resort.
    /// </summary>
    public static int AppPort(TimeSpan wait, int preferred = PreferredPort)
    {
        for (var until = DateTime.UtcNow + wait; !IsFree(preferred); Thread.Sleep(250))
            if (DateTime.UtcNow >= until)
                return Enumerable.Range(preferred + 1, 3).Cast<int?>().FirstOrDefault(p => IsFree(p!.Value)) ?? FreePort();
        return preferred;
    }

    private static bool IsFree(int port)
    {
        try
        {
            using var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>Whether this app is open already: its own host answers on the port. One that is closing doesn't any more.</summary>
    public static bool IsOpen(int port = PreferredPort)
    {
        // Asking where nobody listens takes Windows two seconds to give up on.
        if (IsFree(port)) return false;
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
            using var res = http.Send(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/status"));
            using var body = new StreamReader(res.Content.ReadAsStream());
            return res.IsSuccessStatusCode && body.ReadToEnd().Contains("\"gameVersion\"", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return false;
        }
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>The React build embedded in <paramref name="app"/> (src/EmbedUi.targets), or null when it wasn't built.</summary>
    public static IFileProvider? EmbeddedUi(Assembly app)
    {
        var provider = new ManifestEmbeddedFileProvider(app, "wwwroot");
        return provider.GetFileInfo("index.html").Exists ? provider : null;
    }
}
