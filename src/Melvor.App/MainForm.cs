using Microsoft.Web.WebView2.WinForms;

namespace Melvor.App;

/// <summary>Main window: a WebView2 showing the React UI served by the local host.</summary>
internal sealed class MainForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Uri _start;

    public MainForm(Uri start)
    {
        _start = start;
        Text = "Melvor II Foreman";
        // Window and taskbar icon (the exe icon itself comes from ApplicationIcon).
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico"))
            if (icon is not null) Icon = new Icon(icon);
        ClientSize = new Size(1440, 900);
        MinimumSize = new Size(1280, 720);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        Load += async (_, _) =>
        {
            // User data (cookies, cache) for the WebView lives next to our cache, not next to the exe.
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MelvorIIForeman", "webview"));
            await _web.EnsureCoreWebView2Async(env);
            // Keep navigation inside the tool; external links open in the default browser.
            _web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            _web.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(_start.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };
            // UI → window: the UI scale setting scales the whole page with the WebView's own zoom (like Ctrl +),
            // so pop-ups and overlays that position themselves in pixels stay aligned.
            _web.CoreWebView2.WebMessageReceived += (_, e) => OnWebMessage(e.WebMessageAsJson);
            _web.Source = _start;
        };
    }

    /// <summary>Handles <c>{ "type": "uiScale", "factor": 1.15 }</c> from the UI.</summary>
    private void OnWebMessage(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Object
                && root.TryGetProperty("type", out var type) && type.GetString() == "uiScale"
                && root.TryGetProperty("factor", out var factor) && factor.TryGetDouble(out var f))
                _web.ZoomFactor = Math.Clamp(f, 0.5, 2.0);
        }
        catch (System.Text.Json.JsonException)
        {
            // Not a message for us.
        }
    }

    private static void OpenExternal(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true });
    }
}
