using System.Runtime.InteropServices;

namespace Companion;

// Finds this app's pinned taskbar button, so a launch from the Start menu, a shortcut or the hotkey
// still opens the popup right above it. Windows has no API for a taskbar button's position, so we ask
// UI Automation for the button whose AutomationId is "Appid: <our exe path>" (how the Windows 11
// taskbar names a pinned desktop app). Any failure just means "not found" and the popup uses its corner.
static class TaskbarPlacement
{
    public static Task<Point?> FindButtonAsync(Point preferred) =>
        Task.Run(() => { try { return Find(preferred); } catch { return null; } });

    static Point? Find(Point preferred)
    {
        if (Environment.ProcessPath is not { } exe) return null;
        var uia = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
        var condition = uia.CreatePropertyCondition(30011 /* AutomationId */, "Appid: " + exe);
        // With taskbars on several monitors the button can be on each; prefer the one where the user is.
        foreach (var bar in Taskbars().OrderByDescending(h => Screen.FromHandle(h).Bounds.Contains(preferred)))
        {
            if (uia.ElementFromHandle(bar)?.FindFirst(4 /* TreeScope_Descendants */, condition) is { } button &&
                button.GetCurrentPropertyValue(30001 /* BoundingRectangle */) is double[] { Length: 4 } r && r[2] > 0 && r[3] > 0)
                return new Point((int)(r[0] + r[2] / 2), (int)(r[1] + r[3] / 2));
        }
        return null;
    }

    static List<IntPtr> Taskbars()
    {
        var bars = new List<IntPtr>();
        var h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        if (h != IntPtr.Zero) bars.Add(h);
        for (h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;) bars.Add(h);
        return bars;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowTitle);

    // Just the UI Automation methods we call. The _NN placeholders keep each method at its vtable slot
    // (IUnknown is 0-2), checked against UIAutomationClient.h.
    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationCondition { }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void _03(); void _04();
        IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
        void _06(); void _07(); void _08(); void _09();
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
