using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Companion;

internal enum TaskbarEdge { None, Left, Top, Right, Bottom }

internal readonly record struct MonitorLayout(
    Rectangle Bounds,
    Rectangle WorkingArea,
    int Dpi,
    Rectangle? TaskbarRect = null);

internal readonly record struct ScreenTarget(
    IntPtr HMonitor,
    bool Primary,
    MonitorLayout Layout,
    IntPtr TaskbarHwnd);

internal static class TaskbarPlacement
{
    const uint MONITOR_DEFAULTTONEAREST = 2;
    const int TreeScopeDescendants = 4;
    const int UIA_BoundingRectanglePropertyId = 30001;
    const int UIA_ControlTypePropertyId = 30003;
    const int UIA_NamePropertyId = 30005;
    const int UIA_AutomationIdPropertyId = 30011;
    const int UIA_ClassNamePropertyId = 30012;
    const int UIA_ButtonControlTypeId = 50000;
    static readonly Guid CUIAutomationClsid = new("ff48dba4-60ef-4201-aa87-54103eef594e");

    internal static (Rectangle UsableArea, Rectangle TaskbarBand, TaskbarEdge Edge) ResolveTaskbar(MonitorLayout m)
    {
        var b = m.Bounds;
        var wa = m.WorkingArea;

        if (m.TaskbarRect is { Width: > 0, Height: > 0 } tb)
        {
            var horizontal = tb.Width >= tb.Height;
            if (horizontal && tb.Height < b.Height / 2)
            {
                var top = tb.Top + tb.Height / 2 < b.Top + b.Height / 2;
                if (top)
                    return (Rectangle.FromLTRB(wa.Left, Math.Max(wa.Top, b.Top + tb.Height), wa.Right, wa.Bottom),
                        new Rectangle(b.Left, b.Top, b.Width, tb.Height), TaskbarEdge.Top);
                return (Rectangle.FromLTRB(wa.Left, wa.Top, wa.Right, Math.Min(wa.Bottom, b.Bottom - tb.Height)),
                    new Rectangle(b.Left, b.Bottom - tb.Height, b.Width, tb.Height), TaskbarEdge.Bottom);
            }
            if (!horizontal && tb.Width < b.Width / 2)
            {
                var left = tb.Left + tb.Width / 2 < b.Left + b.Width / 2;
                if (left)
                    return (Rectangle.FromLTRB(Math.Max(wa.Left, b.Left + tb.Width), wa.Top, wa.Right, wa.Bottom),
                        new Rectangle(b.Left, b.Top, tb.Width, b.Height), TaskbarEdge.Left);
                return (Rectangle.FromLTRB(wa.Left, wa.Top, Math.Min(wa.Right, b.Right - tb.Width), wa.Bottom),
                    new Rectangle(b.Right - tb.Width, b.Top, tb.Width, b.Height), TaskbarEdge.Right);
            }
        }

        if (wa != b)
        {
            if (wa.Bottom < b.Bottom) return (wa, Rectangle.FromLTRB(b.Left, wa.Bottom, b.Right, b.Bottom), TaskbarEdge.Bottom);
            if (wa.Top > b.Top) return (wa, Rectangle.FromLTRB(b.Left, b.Top, b.Right, wa.Top), TaskbarEdge.Top);
            if (wa.Left > b.Left) return (wa, Rectangle.FromLTRB(b.Left, b.Top, wa.Left, b.Bottom), TaskbarEdge.Left);
            if (wa.Right < b.Right) return (wa, Rectangle.FromLTRB(wa.Right, b.Top, b.Right, b.Bottom), TaskbarEdge.Right);
        }

        return (wa, Rectangle.Empty, TaskbarEdge.None);
    }

    internal static bool IsPointOnTaskbar(MonitorLayout m, Point point)
    {
        var (_, band, _) = ResolveTaskbar(m);
        return !band.IsEmpty && band.Contains(point);
    }

    // Clamps a taskbar button's center into the monitor's taskbar band so hidden auto-hide rects stay on-monitor.
    internal static Point ProjectAnchor(MonitorLayout m, Rectangle buttonRect)
    {
        var cx = buttonRect.Left + buttonRect.Width / 2;
        var cy = buttonRect.Top + buttonRect.Height / 2;
        var (_, band, _) = ResolveTaskbar(m);
        var area = !band.IsEmpty ? band : m.Bounds;
        return new Point(
            Math.Clamp(cx, area.Left, Math.Max(area.Left, area.Right - 1)),
            Math.Clamp(cy, area.Top, Math.Max(area.Top, area.Bottom - 1)));
    }

    internal static Rectangle CalculateBounds(MonitorLayout m, Point? anchor)
    {
        var (ua, _, edge) = ResolveTaskbar(m);
        var scale = (m.Dpi > 0 ? m.Dpi : 96) / 96.0;
        var margin = (int)(12 * scale);
        var w = Math.Min((int)(420 * scale), Math.Max(1, ua.Width - margin * 2));
        var h = Math.Min((int)(720 * scale), Math.Max(1, ua.Height - margin * 2));
        var x = edge == TaskbarEdge.Left ? ua.Left + margin : ua.Right - w - margin;
        var y = edge == TaskbarEdge.Top ? ua.Top + margin : ua.Bottom - h - margin;

        if (anchor is { } p)
        {
            var horizontal = edge is TaskbarEdge.Top or TaskbarEdge.Bottom or TaskbarEdge.None;
            if (horizontal) x = Math.Clamp(p.X - w / 2, ua.Left + margin, Math.Max(ua.Left + margin, ua.Right - w - margin));
            else y = Math.Clamp(p.Y - h / 2, ua.Top + margin, Math.Max(ua.Top + margin, ua.Bottom - h - margin));
        }

        return new Rectangle(x, y, w, h);
    }

    internal static List<ScreenTarget> OrderTargets(IReadOnlyList<ScreenTarget> screens, IntPtr preferredMonitor)
    {
        var ordered = new List<ScreenTarget>(screens.Count);
        void AddIf(Func<ScreenTarget, bool> match)
        {
            foreach (var s in screens)
                if (s.TaskbarHwnd != IntPtr.Zero && match(s) && !ordered.Any(o => o.HMonitor == s.HMonitor))
                    ordered.Add(s);
        }
        if (preferredMonitor != IntPtr.Zero) AddIf(s => s.HMonitor == preferredMonitor);
        AddIf(s => s.Primary);
        AddIf(_ => true);
        return ordered;
    }

    // Ranks how well a taskbar UIA button matches this app: 3=exact exe path, 2=KnownFolder/exe suffix, 1=Win10 name, 0=no match.
    internal static int MatchButtonScore(string automationId, string className, string name, string appId, string appName, string? processPath)
    {
        if (className.StartsWith("SystemTray.", StringComparison.OrdinalIgnoreCase) ||
            automationId.Equals("NotifyItemIcon", StringComparison.OrdinalIgnoreCase) ||
            automationId.Equals("SystemTrayIcon", StringComparison.OrdinalIgnoreCase))
            return 0;

        if (automationId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
        {
            var value = automationId["Appid:".Length..].Trim();
            if (!string.IsNullOrEmpty(processPath) &&
                value.Equals(processPath, StringComparison.OrdinalIgnoreCase))
                return 3;
            var exeName = !string.IsNullOrEmpty(processPath) ? Path.GetFileName(processPath) : null;
            if ((!string.IsNullOrEmpty(exeName) &&
                 !exeName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
                 value.EndsWith("\\" + exeName, StringComparison.OrdinalIgnoreCase)) ||
                value.EndsWith("\\" + appId + ".exe", StringComparison.OrdinalIgnoreCase))
                return 2;
            return 0;
        }

        if (MatchesPrefix(name, appName) || MatchesPrefix(name, appId))
            return 1;

        return 0;
    }

    static bool MatchesPrefix(string value, string prefix)
    {
        if (string.IsNullOrEmpty(prefix) || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        return value.Length == prefix.Length || value[prefix.Length] is ' ' or '-';
    }

    public static List<ScreenTarget> GetScreens(int fallbackDpi)
    {
        var taskbars = EnumerateTaskbars();
        var list = new List<ScreenTarget>();
        foreach (var screen in Screen.AllScreens)
        {
            var center = new POINT { X = screen.Bounds.Left + screen.Bounds.Width / 2, Y = screen.Bounds.Top + screen.Bounds.Height / 2 };
            var hmon = MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST);
            var dpi = GetMonitorDpi(hmon, fallbackDpi);
            var tb = taskbars.FirstOrDefault(t => t.HMonitor == hmon);
            var layout = new MonitorLayout(screen.Bounds, screen.WorkingArea, dpi, tb.Hwnd != IntPtr.Zero ? tb.Rect : null);
            list.Add(new ScreenTarget(hmon, screen.Primary, layout, tb.Hwnd));
        }
        return list;
    }

    public static ScreenTarget GetScreenForPoint(IReadOnlyList<ScreenTarget> screens, Point point)
    {
        var hmon = MonitorFromPoint(new POINT { X = point.X, Y = point.Y }, MONITOR_DEFAULTTONEAREST);
        foreach (var s in screens) if (s.HMonitor == hmon) return s;
        foreach (var s in screens) if (s.Layout.Bounds.Contains(point)) return s;
        foreach (var s in screens) if (s.Primary) return s;
        return screens[0];
    }

    public static async Task<(ScreenTarget Target, Point Anchor)?> FindTaskbarButtonAsync(
        IReadOnlyList<ScreenTarget> candidates, AppInfo app, int timeoutMs = 250)
    {
        if (candidates.Count == 0) return null;
        var processPath = Environment.ProcessPath;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var remaining = Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds);
            var task = Task.Run(() => FindInCandidates(candidates, app.Id, app.Name, processPath));
            var completed = await Task.WhenAny(task, Task.Delay(remaining));
            if (completed == task && task.IsCompletedSuccessfully && task.Result is { } found)
                return found;
            if (completed != task) return null;
            var delay = Math.Min(50, timeoutMs - (int)sw.ElapsedMilliseconds);
            if (delay <= 0) return null;
            await Task.Delay(delay);
        }
        return null;
    }

    public static (ScreenTarget Target, Point Anchor)? FindTaskbarButtonSync(
        IReadOnlyList<ScreenTarget> candidates, AppInfo app, int timeoutMs = 250)
    {
        if (candidates.Count == 0) return null;
        var processPath = Environment.ProcessPath;
        var task = Task.Run(() => FindInCandidates(candidates, app.Id, app.Name, processPath));
        return task.Wait(timeoutMs) && task.IsCompletedSuccessfully ? task.Result : null;
    }

    static (ScreenTarget Target, Point Anchor)? FindInCandidates(
        IReadOnlyList<ScreenTarget> candidates, string appId, string appName, string? processPath)
    {
        try
        {
            var uia = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(CUIAutomationClsid)!)!;
            foreach (var target in candidates)
            {
                if (FindButtonRect(uia, target.TaskbarHwnd, appId, appName, processPath) is { } rect)
                    return (target, ProjectAnchor(target.Layout, rect));
            }
        }
        catch { }
        return null;
    }

    static Rectangle? FindButtonRect(IUIAutomation uia, IntPtr taskbarHwnd, string appId, string appName, string? processPath)
    {
        var root = uia.ElementFromHandle(taskbarHwnd);
        if (root == null) return null;

        // Fast path on Windows 11: exact Appid match avoids scanning all buttons and never matches Win10 tray icons.
        if (!string.IsNullOrEmpty(processPath))
        {
            var exactCond = uia.CreatePropertyCondition(UIA_AutomationIdPropertyId, "Appid: " + processPath);
            if (root.FindFirst(TreeScopeDescendants, exactCond) is { } exact && TryGetRect(exact, out var exactRect))
                return exactRect;
        }

        // On Windows 10, MSTaskListWClass holds taskbar buttons without tray icons.
        // Windows 11 keeps an empty legacy stub, so fall through to the taskbar root only when it has no buttons.
        var win10List = FindWin10TaskList(taskbarHwnd);
        if (win10List != IntPtr.Zero)
        {
            var (win10Rect, hasButtons) = FindInButtons(uia.ElementFromHandle(win10List), uia, appId, appName, processPath);
            if (hasButtons) return win10Rect;
        }

        return FindInButtons(root, uia, appId, appName, processPath).Rect;
    }

    static (Rectangle? Rect, bool HasButtons) FindInButtons(
        IUIAutomationElement? root, IUIAutomation uia, string appId, string appName, string? processPath)
    {
        if (root == null) return (null, false);
        var btnCond = uia.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ButtonControlTypeId);
        var buttons = root.FindAll(TreeScopeDescendants, btnCond);
        if (buttons == null || buttons.Length == 0) return (null, false);

        int bestScore = 0;
        Rectangle? bestRect = null;
        var count = buttons.Length;
        for (var i = 0; i < count; i++)
        {
            var el = buttons.GetElement(i);
            var aid = el.GetCurrentPropertyValue(UIA_AutomationIdPropertyId) as string ?? "";
            if (aid.Equals("NotifyItemIcon", StringComparison.OrdinalIgnoreCase) ||
                aid.Equals("SystemTrayIcon", StringComparison.OrdinalIgnoreCase))
                continue;

            int score;
            if (aid.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
            {
                score = MatchButtonScore(aid, "", "", appId, appName, processPath);
            }
            else
            {
                var cls = el.GetCurrentPropertyValue(UIA_ClassNamePropertyId) as string ?? "";
                var name = el.GetCurrentPropertyValue(UIA_NamePropertyId) as string ?? "";
                score = MatchButtonScore(aid, cls, name, appId, appName, processPath);
            }

            if (score > bestScore && TryGetRect(el, out var rect))
            {
                bestScore = score;
                bestRect = rect;
                if (score == 3) break;
            }
        }
        return (bestRect, true);
    }

    static bool TryGetRect(IUIAutomationElement el, out Rectangle rect)
    {
        if (el.GetCurrentPropertyValue(UIA_BoundingRectanglePropertyId) is double[] r && r.Length == 4 && r[2] > 0 && r[3] > 0)
        {
            rect = new Rectangle((int)Math.Round(r[0]), (int)Math.Round(r[1]), (int)Math.Round(r[2]), (int)Math.Round(r[3]));
            return true;
        }
        rect = Rectangle.Empty;
        return false;
    }

    static IntPtr FindWin10TaskList(IntPtr taskbarHwnd)
    {
        var rebar = FindWindowEx(taskbarHwnd, IntPtr.Zero, "ReBarWindow32", null);
        if (rebar != IntPtr.Zero)
        {
            var taskSw = FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null);
            if (taskSw != IntPtr.Zero) return FindWindowEx(taskSw, IntPtr.Zero, "MSTaskListWClass", null);
        }
        var worker = FindWindowEx(taskbarHwnd, IntPtr.Zero, "WorkerW", null);
        return worker != IntPtr.Zero ? FindWindowEx(worker, IntPtr.Zero, "MSTaskListWClass", null) : IntPtr.Zero;
    }

    static List<(IntPtr Hwnd, IntPtr HMonitor, Rectangle Rect)> EnumerateTaskbars()
    {
        var list = new List<(IntPtr, IntPtr, Rectangle)>();
        var buf = new char[64];
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var len = GetClassName(hwnd, buf, buf.Length);
            if (len > 0)
            {
                var cls = new ReadOnlySpan<char>(buf, 0, len);
                if ((cls.SequenceEqual("Shell_TrayWnd") || cls.SequenceEqual("Shell_SecondaryTrayWnd")) &&
                    GetWindowRect(hwnd, out var r))
                {
                    var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    if (rect.Width > 0 && rect.Height > 0)
                        list.Add((hwnd, MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), rect));
                }
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static int GetMonitorDpi(IntPtr hMonitor, int fallbackDpi)
    {
        try
        {
            if (hMonitor != IntPtr.Zero && GetDpiForMonitor(hMonitor, 0, out var dpiX, out _) == 0 && dpiX > 0)
                return (int)dpiX;
        }
        catch { }
        return fallbackDpi > 0 ? fallbackDpi : 96;
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowTitle);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationCondition { }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void _03(); void _04();
        IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
        IUIAutomationElementArray? FindAll(int scope, IUIAutomationCondition condition);
        void _07(); void _08(); void _09();
        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetCurrentPropertyValue(int propertyId);
    }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void _03(); void _04(); void _05();
        IUIAutomationElement? ElementFromHandle(IntPtr hwnd);
        void _07(); void _08(); void _09(); void _10(); void _11(); void _12(); void _13(); void _14();
        void _15(); void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    }
}
