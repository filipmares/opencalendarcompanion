using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace Companion;

// The borderless popup, like the original companion apps. It lives on the taskbar:
// "hidden" means minimized, so its taskbar button (pinnable) is always there. Clicking the
// button restores it right above the button; clicking it again or clicking away minimizes it.
public sealed class PopupForm : Form
{
    const int HotkeyId = 1;
    const int WM_SYSCOMMAND = 0x0112, SC_MINIMIZE = 0xF020, SC_RESTORE = 0xF120;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    readonly WebView2 view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x1F, 0x1F, 0x1F) };
    readonly AppInfo app;
    readonly PopupScreenPreference screenPreference = new();
    DateTime lastHidden;
    bool restoring;

    // Handles the app's own web messages (anything the shared host doesn't): (type, message).
    public Func<string, JsonElement, Task>? AppMessage;

    public PopupForm(AppInfo app)
    {
        this.app = app;
        Text = app.Name;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
        Icon = AppIcon.Get();
        Controls.Add(view);
        if (Environment.GetEnvironmentVariable("OCC_PIN") != "1") Deactivate += (_, _) => HidePopup();
    }

    // WS_MINIMIZEBOX | WS_SYSMENU let the taskbar button minimize and restore a borderless window.
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.Style |= 0x00020000 | 0x00080000; return cp; }
    }

    public bool IsOpen => Visible && WindowState != FormWindowState.Minimized;

    public async Task InitAsync(CoreWebView2Environment env)
    {
        Opacity = 0;
        Location = new Point(-20000, -20000);
        Size = new Size(420, 720);
        Show();
        await view.EnsureCoreWebView2Async(env);
        var cw = view.CoreWebView2;
        cw.AddWebResourceRequestedFilter($"https://{app.VirtualHost}/*", CoreWebView2WebResourceContext.All);
        cw.WebResourceRequested += (_, e) => e.Response = ServeEmbedded(env, app, e.Request.Uri);
        cw.Settings.AreDefaultContextMenusEnabled = false;
        cw.Settings.IsStatusBarEnabled = false;
        cw.Settings.AreDevToolsEnabled = Debugger.IsAttached || Environment.GetEnvironmentVariable("OCC_DEVTOOLS") == "1";
        cw.Settings.IsZoomControlEnabled = false;
        cw.WebMessageReceived += OnMessage;
        cw.NewWindowRequested += (_, e) => { e.Handled = true; OpenUrl(e.Uri); };
        cw.Navigate($"https://{app.VirtualHost}/index.html");
        WindowState = FormWindowState.Minimized;
        Opacity = 1;

        var corner = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
        RegisterHotKey(Handle, HotkeyId, 0x0001 | 0x0002 | 0x4000, (uint)app.Hotkey); // Ctrl+Alt+key, no repeat
    }

    static CoreWebView2WebResourceResponse ServeEmbedded(CoreWebView2Environment env, AppInfo app, string url)
    {
        var path = new Uri(url).AbsolutePath.TrimStart('/');
        var stream = app.Resources.GetManifestResourceStream("wwwroot/" + path);
        if (stream == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Path.GetExtension(path) switch
        {
            ".html" => "text/html", ".css" => "text/css", ".js" => "text/javascript",
            ".svg" => "image/svg+xml", ".png" => "image/png", _ => "application/octet-stream",
        };
        return env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}; charset=utf-8");
    }

    public void Toggle()
    {
        if (IsOpen) { HidePopup(); return; }
        // Clicking the tray icon deactivates (minimizes) us first; don't immediately re-show.
        if ((DateTime.UtcNow - lastHidden).TotalMilliseconds < 300) return;
        ShowPopup(screenPreference.LauncherAnchor(Cursor.Position));
    }

    Point? lastAnchor;

    // Cold-start open: prefer our actual taskbar button on the launch/cursor monitor, falling back
    // to launchPoint (if on a taskbar) and finally the taskbar-adjacent corner.
    public async Task ShowInitialPopupAsync(Point launchPoint)
    {
        var screens = TaskbarPlacement.GetScreens(DeviceDpi);
        var launchScreen = TaskbarPlacement.GetScreenForPoint(screens, launchPoint);
        var launchOnTaskbar = TaskbarPlacement.IsPointOnTaskbar(launchScreen.Layout, launchPoint);
        var preferred = launchOnTaskbar ? launchScreen : TaskbarPlacement.GetScreenForPoint(screens, Cursor.Position);
        var candidates = launchOnTaskbar
            ? (launchScreen.TaskbarHwnd != IntPtr.Zero ? new List<ScreenTarget> { launchScreen } : new List<ScreenTarget>())
            : TaskbarPlacement.OrderTargets(screens, preferred.HMonitor);

        var hiddenBefore = lastHidden;
        var found = await TaskbarPlacement.FindTaskbarButtonAsync(candidates, app);
        if (IsDisposed || Disposing || IsOpen || lastHidden != hiddenBefore) return;

        if (found is { } match)
        {
            lastAnchor = match.Anchor;
            ShowAt(match.Target.Layout, match.Anchor);
        }
        else if (launchOnTaskbar)
        {
            lastAnchor = launchPoint;
            ShowAt(launchScreen.Layout, launchPoint);
        }
        else
        {
            ShowAt(preferred.Layout, null);
        }
    }

    public void ShowPopupFromLauncher()
    {
        var cursor = Cursor.Position;
        var screens = TaskbarPlacement.GetScreens(DeviceDpi);
        var onTaskbar = TaskbarPlacement.IsPointOnTaskbar(TaskbarPlacement.GetScreenForPoint(screens, cursor).Layout, cursor);
        ShowPopup(screenPreference.LauncherAnchor(cursor, onTaskbar), screens);
    }

    // anchor: where the user clicked (taskbar button, tray icon, or a second-instance launch).
    // If it's on a taskbar, anchor right next to it; otherwise stay on the last-used monitor and reuse
    // lastAnchor or locate our taskbar button.
    public void ShowPopup(Point? anchor = null) => ShowPopup(anchor, TaskbarPlacement.GetScreens(DeviceDpi));

    void ShowPopup(Point? anchor, IReadOnlyList<ScreenTarget> screens)
    {
        if (anchor is { } a)
        {
            var clickScreen = TaskbarPlacement.GetScreenForPoint(screens, a);
            if (TaskbarPlacement.IsPointOnTaskbar(clickScreen.Layout, a))
            {
                lastAnchor = a;
                ShowAt(clickScreen.Layout, a);
                return;
            }
        }

        var targetScreen = TaskbarPlacement.GetScreenForPoint(screens, screenPreference.Select(null, anchor ?? Cursor.Position));

        if (lastAnchor is { } saved)
        {
            var savedScreen = TaskbarPlacement.GetScreenForPoint(screens, saved);
            if (savedScreen.HMonitor == targetScreen.HMonitor && TaskbarPlacement.IsPointOnTaskbar(savedScreen.Layout, saved))
            {
                ShowAt(savedScreen.Layout, saved);
                return;
            }
            lastAnchor = null;
        }

        var candidates = screenPreference.HasPreference
            ? (targetScreen.TaskbarHwnd != IntPtr.Zero ? new List<ScreenTarget> { targetScreen } : new List<ScreenTarget>())
            : TaskbarPlacement.OrderTargets(screens, targetScreen.HMonitor);
        if (TaskbarPlacement.FindTaskbarButtonSync(candidates, app) is { } match)
        {
            lastAnchor = match.Anchor;
            ShowAt(match.Target.Layout, match.Anchor);
            return;
        }

        ShowAt(targetScreen.Layout, null);
    }

    void ShowAt(MonitorLayout monitor, Point? anchor)
    {
        screenPreference.Remember(monitor.Bounds.Location);
        var bounds = TaskbarPlacement.CalculateBounds(monitor, anchor);

        // Cloak while restoring so the window doesn't flash at its old spot or play the restore animation.
        Cloak(true);
        restoring = true;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Bounds = bounds;
        // Crossing to a monitor with different DPI triggers WM_DPICHANGED and rescales Bounds; reapply once settled.
        if (Bounds != bounds) Bounds = bounds;
        restoring = false;
        Cloak(false);
        Activate();
        view.Focus();
        Post(new { type = "shown" });
    }

    public void HidePopup()
    {
        if (!IsOpen) return;
        WindowState = FormWindowState.Minimized;
        lastHidden = DateTime.UtcNow;
    }

    void Cloak(bool on)
    {
        var v = on ? 1 : 0;
        DwmSetWindowAttribute(Handle, 13, ref v, sizeof(int)); // DWMWA_CLOAK
    }

    FormWindowState lastState;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // Restored by something other than WM_SYSCOMMAND (e.g. Alt+Tab): put it in the right place.
        if (!restoring && lastState == FormWindowState.Minimized && WindowState == FormWindowState.Normal)
            BeginInvoke(() => ShowPopup());
        lastState = WindowState;
    }

    public void RequestRefresh() => Post(new { type = "refresh" });

    public void Post(object message)
    {
        if (view.CoreWebView2 != null) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    }

    public static string Str(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var m = doc.RootElement;
        var type = Str(m, "type");
        switch (type)
        {
            case "join": Join(Str(m, "url")); break;
            case "open": OpenUrl(Str(m, "url")); break;
            case "copy":
                try { if (Str(m, "text").Length > 0) Clipboard.SetText(Str(m, "text")); }
                catch (ExternalException) { } // clipboard held by another app
                break;
            case "mail": OpenUrl(MailtoUrl(Str(m, "to"), Str(m, "subject"))); break;
            case "hide": HidePopup(); break;
            default:
                if (AppMessage != null) await AppMessage(type, m.Clone());
                break;
        }
    }

    // Replies to a {type, id} request with {type:"data", id, ...result} or {type:"error", id, message}.
    public async Task ReplyAsync(JsonElement m, Func<Task<object>> work)
    {
        var id = m.TryGetProperty("id", out var v) ? v.GetInt32() : 0;
        try { Post(new { type = "data", id, data = await work() }); }
        catch (Exception ex) { Post(new { type = "error", id, message = ex.Message }); }
    }

    public static void Join(string url)
    {
        // Prefer the Teams desktop client when it's installed; otherwise the browser handles it.
        if (url.StartsWith("https://teams.microsoft.com/", StringComparison.OrdinalIgnoreCase) && Registry.ClassesRoot.OpenSubKey("msteams") != null)
            url = "msteams:" + url["https:".Length..];
        OpenUrl(url);
    }

    internal static string MailtoUrl(string to, string subject) =>
        "mailto:" + Uri.EscapeDataString(to).Replace("%40", "@", StringComparison.OrdinalIgnoreCase) +
        "?subject=" + Uri.EscapeDataString(subject);

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto" or "msteams")) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == HotkeyId) { if (IsOpen) HidePopup(); else ShowPopup(); return; } // WM_HOTKEY
        if (m.Msg == WM_SYSCOMMAND)
        {
            var cmd = (int)m.WParam & 0xFFF0;
            if (cmd == SC_MINIMIZE) { HidePopup(); return; }
            if (cmd == SC_RESTORE && WindowState == FormWindowState.Minimized)
            {
                // Clicking our taskbar button while open first deactivates (minimizes) us,
                // then the taskbar asks to restore. Treat that pair as "close".
                if ((DateTime.UtcNow - lastHidden).TotalMilliseconds >= 300) ShowPopup(Cursor.Position);
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyId);
        base.OnFormClosed(e);
    }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

internal sealed class PopupScreenPreference
{
    Point? lastScreenPoint;

    internal bool HasPreference => lastScreenPoint.HasValue;
    internal Point? LauncherAnchor(Point cursor, bool onTaskbar = false) =>
        onTaskbar || lastScreenPoint is null ? cursor : null;
    internal Point Select(Point? anchor, Point cursor) => anchor ?? lastScreenPoint ?? cursor;
    internal void Remember(Point screenPoint) => lastScreenPoint = screenPoint;
}
