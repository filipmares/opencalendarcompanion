using System.Drawing;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class TaskbarPlacementTests
{
    [Fact]
    public void DockedBottomTaskbarCentersAboveAnchorWithScaledMargin()
    {
        // 4K at 150% DPI (144 DPI): scale=1.5, w=630, h=1080, margin=18
        var monitor = new MonitorLayout(
            Bounds: new Rectangle(0, 0, 3840, 2160),
            WorkingArea: new Rectangle(0, 0, 3840, 2112),
            Dpi: 144);

        var rect = TaskbarPlacement.CalculateBounds(monitor, new Point(1763, 2136));

        Assert.Equal(new Rectangle(1448, 1014, 630, 1080), rect);
        Assert.True(TaskbarPlacement.IsPointOnTaskbar(monitor, new Point(1763, 2136)));
        Assert.False(TaskbarPlacement.IsPointOnTaskbar(monitor, new Point(1763, 1400)));
    }

    [Fact]
    public void DockedBottomTaskbarFallsBackToBottomRightCornerWithoutAnchor()
    {
        var monitor = new MonitorLayout(
            Bounds: new Rectangle(0, 0, 1920, 1080),
            WorkingArea: new Rectangle(0, 0, 1920, 1032),
            Dpi: 96);

        var rect = TaskbarPlacement.CalculateBounds(monitor, anchor: null);

        Assert.Equal(new Rectangle(1920 - 420 - 12, 1032 - 720 - 12, 420, 720), rect);
    }

    [Fact]
    public void SecondaryNegativeCoordinateHighDpiMonitorComputesExactBounds()
    {
        // Secondary left monitor at 200% DPI (192 DPI): scale=2.0, w=840, h=1440, margin=24
        var monitor = new MonitorLayout(
            Bounds: new Rectangle(-2880, 0, 2880, 2160),
            WorkingArea: new Rectangle(-2880, 0, 2880, 2096),
            Dpi: 192);

        var rect = TaskbarPlacement.CalculateBounds(monitor, new Point(-1649, 2128));

        Assert.Equal(new Rectangle(-2069, 632, 840, 1440), rect);
    }

    [Fact]
    public void TopLeftAndRightDockedTaskbarsAnchorOnInwardSide()
    {
        var top = new MonitorLayout(new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 48, 1920, 1032), 96);
        Assert.Equal(new Rectangle(790, 60, 420, 720), TaskbarPlacement.CalculateBounds(top, new Point(1000, 20)));

        var left = new MonitorLayout(new Rectangle(0, 0, 1920, 1080), new Rectangle(64, 0, 1856, 1080), 96);
        Assert.Equal(new Rectangle(76, 140, 420, 720), TaskbarPlacement.CalculateBounds(left, new Point(30, 500)));

        var right = new MonitorLayout(new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1856, 1080), 96);
        Assert.Equal(new Rectangle(1424, 140, 420, 720), TaskbarPlacement.CalculateBounds(right, new Point(1890, 500)));
    }

    [Fact]
    public void ClampsHorizontalAndVerticalOverflowWithinUsableArea()
    {
        var small = new MonitorLayout(new Rectangle(0, 0, 800, 600), new Rectangle(0, 0, 800, 560), 96);

        var nearLeft = TaskbarPlacement.CalculateBounds(small, new Point(20, 580));
        Assert.Equal(12, nearLeft.Left);
        Assert.Equal(560 - 24, nearLeft.Height);
        Assert.Equal(12, nearLeft.Top);

        var nearRight = TaskbarPlacement.CalculateBounds(small, new Point(790, 580));
        Assert.Equal(800 - 420 - 12, nearRight.Left);
    }

    [Fact]
    public void AutoHideTaskbarClearsFullUnhiddenHeightAndProjectsOffscreenButton()
    {
        // Auto-hide taskbar currently slid off-screen at y=2158..2206 (48px tall)
        var monitor = new MonitorLayout(
            Bounds: new Rectangle(0, 0, 3840, 2160),
            WorkingArea: new Rectangle(0, 0, 3840, 2160),
            Dpi: 144,
            TaskbarRect: new Rectangle(0, 2158, 3840, 48));

        Assert.True(TaskbarPlacement.IsPointOnTaskbar(monitor, new Point(1763, 2136)));
        Assert.False(TaskbarPlacement.IsPointOnTaskbar(monitor, new Point(1763, 2100)));

        var projected = TaskbarPlacement.ProjectAnchor(monitor, new Rectangle(1741, 2158, 45, 48));
        Assert.Equal(1763, projected.X);
        Assert.True(monitor.Bounds.Contains(projected));
        Assert.True(TaskbarPlacement.IsPointOnTaskbar(monitor, projected));

        var rect = TaskbarPlacement.CalculateBounds(monitor, projected);
        Assert.Equal(new Rectangle(1448, 1014, 630, 1080), rect);
    }

    [Theory]
    // Top auto-hide slid off-edge (-46..2), button off-edge at y=-46
    [InlineData(0, 0, 1920, 1080, 0, -46, 1920, 48, 980, -46, 40, 48, 790, 60)]
    // Left auto-hide slid off-edge (-62..2), button off-edge at x=-62
    [InlineData(0, 0, 1920, 1080, -62, 0, 64, 1080, -62, 480, 64, 40, 76, 140)]
    // Right auto-hide slid off-edge (1918..1982), button off-edge at x=1918
    [InlineData(0, 0, 1920, 1080, 1918, 0, 64, 1080, 1918, 480, 64, 40, 1424, 140)]
    // Docked top taskbar with another docked bar at the bottom (working area shrunk on both edges)
    [InlineData(0, 48, 1920, 992, 0, 0, 1920, 48, 980, 0, 40, 48, 790, 60)]
    public void TaskbarRectHandlesNonBottomEdgesAndCompetingAppbars(
        int waX, int waY, int waW, int waH,
        int tbX, int tbY, int tbW, int tbH,
        int btnX, int btnY, int btnW, int btnH,
        int expectedX, int expectedY)
    {
        var monitor = new MonitorLayout(
            Bounds: new Rectangle(0, 0, 1920, 1080),
            WorkingArea: new Rectangle(waX, waY, waW, waH),
            Dpi: 96,
            TaskbarRect: new Rectangle(tbX, tbY, tbW, tbH));

        var projected = TaskbarPlacement.ProjectAnchor(monitor, new Rectangle(btnX, btnY, btnW, btnH));
        Assert.True(TaskbarPlacement.IsPointOnTaskbar(monitor, projected));
        Assert.Equal(new Rectangle(expectedX, expectedY, 420, 720), TaskbarPlacement.CalculateBounds(monitor, projected));
    }

    [Fact]
    public void OrderTargetsPrefersRequestedMonitorThenPrimaryThenOthers()
    {
        var layout = new MonitorLayout(new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1032), 96);
        var screens = new[]
        {
            new ScreenTarget((IntPtr)1, Primary: true, layout, (IntPtr)101),
            new ScreenTarget((IntPtr)2, Primary: false, layout, (IntPtr)102),
            new ScreenTarget((IntPtr)3, Primary: false, layout, IntPtr.Zero), // no taskbar
            new ScreenTarget((IntPtr)4, Primary: false, layout, (IntPtr)104),
        };

        var ordered = TaskbarPlacement.OrderTargets(screens, preferredMonitor: (IntPtr)2);

        Assert.Equal(new[] { (IntPtr)2, (IntPtr)1, (IntPtr)4 }, ordered.Select(s => s.HMonitor));
    }

    [Theory]
    [InlineData(@"Appid: C:\Apps\OpenCalendarCompanion.exe", "Taskbar.TaskListButtonAutomationPeer", "OpenCalendarCompanion - 1 running window pinned", 3)]
    [InlineData(@"Appid: {F1B32785-6FBA-4FCF-9D55-7B8E7F157091}\Programs\OpenCompanion\OpenCalendarCompanion.exe", "Taskbar.TaskListButtonAutomationPeer", "OpenCalendarCompanion pinned", 2)]
    [InlineData("", "", "Open Calendar Companion - 1 running window", 1)]
    [InlineData("", "", "OpenCalendarCompanion", 1)]
    [InlineData("Appid: Microsoft.M365Companions_8wekyb3d8bbwe!Calendar", "Taskbar.TaskListButtonAutomationPeer", "Calendar - 1 running window", 0)]
    [InlineData("Appid: C:\\Apps\\OpenPeopleCompanion.exe", "Taskbar.TaskListButtonAutomationPeer", "OpenPeopleCompanion - 1 running window", 0)]
    [InlineData("NotifyItemIcon", "SystemTray.AccentButton", "Open Calendar Companion", 0)]
    [InlineData("", "SystemTray.AccentButton", "Open Calendar Companion", 0)]
    public void MatchButtonScoreRanksOwnButtonAndRejectsTrayAndOtherApps(string automationId, string className, string name, int expected)
    {
        var score = TaskbarPlacement.MatchButtonScore(
            automationId, className, name,
            appId: "OpenCalendarCompanion",
            appName: "Open Calendar Companion",
            processPath: @"C:\Apps\OpenCalendarCompanion.exe");

        Assert.Equal(expected, score);
    }
}
