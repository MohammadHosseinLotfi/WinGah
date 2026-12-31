using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using WinGah.Interop;

namespace WinGah.Services;

public enum TaskbarEdge
{
    Bottom = 0,
    Top = 1,
    Left = 2,
    Right = 3
}

public enum TaskbarClockDensity
{
    FullHorizontal = 0,
    CompactHorizontal = 1,
    FullVertical = 2,
    CompactVertical = 3,
    HiddenNoSpace = 4,
    MediumHorizontal = 5,
    InlineFullHorizontal = 6,
    InlineCompactHorizontal = 7,
    InlineTimeOnlyHorizontal = 8
}

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public readonly record struct TaskbarShellButton(
    string AutomationId,
    string ClassName,
    int LeftPx,
    int TopPx,
    int RightPx,
    int BottomPx);

public readonly record struct TaskbarSpaceMetrics(
    int AnchorEndPx,
    int ContentEndPx,
    bool HasContentBound);

public readonly record struct TaskbarPlacement(
    bool ShouldBeVisible,
    TaskbarEdge Edge,
    TaskbarClockDensity Density,
    IntPtr TaskbarHwnd,
    IntPtr TrayNotifyHwnd,
    int LeftPx,
    int TopPx,
    double LeftDip,
    double TopDip,
    double WidthDip,
    double HeightDip,
    double TaskbarLeftDip,
    double TaskbarTopDip,
    double TaskbarRightDip,
    double TaskbarBottomDip,
    double MonitorLeftDip,
    double MonitorTopDip,
    double MonitorRightDip,
    double MonitorBottomDip,
    double DpiScale)
{
    public bool IsCompactText => Density is
        TaskbarClockDensity.CompactHorizontal or
        TaskbarClockDensity.CompactVertical or
        TaskbarClockDensity.InlineCompactHorizontal or
        TaskbarClockDensity.InlineTimeOnlyHorizontal;

    public bool IsInlineHorizontal => Density is
        TaskbarClockDensity.InlineFullHorizontal or
        TaskbarClockDensity.InlineCompactHorizontal or
        TaskbarClockDensity.InlineTimeOnlyHorizontal;
}

public sealed class TaskbarPositionService
{
    private const int IdleObstacleRefreshIntervalMs = 15000;
    private const int ActiveObstacleCooldownMs = 1500;
    private const double ShortTaskbarMaxHeightDip = 36.5;
    private const double MediumTaskbarMaxHeightDip = 43.5;
    private const double CompactVerticalThresholdDip = 82.0;
    private const double CompactHorizontalMinGapDip = 48.0;
    private const double CompactHorizontalEstimatedWidthDip = 48.0;
    private const double InlineCompactEstimatedWidthDip = 96.0;
    private const double InlineTimeOnlyEstimatedWidthDip = 48.0;
    private const double VerticalMinGapDip = 40.0;

    private static readonly System.Windows.Automation.Condition TaskbarButtonCondition = new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton));

    private sealed record CachedSpaceState(TaskbarEdge Edge, IntPtr TrayHwnd, TaskbarSpaceMetrics Metrics);

    private int _probeRunning;
    private long _lastProbeTickMs;
    private int _shellActivityDirty;
    private CachedSpaceState? _cachedSpace;
    private TaskbarClockDensity _lastResolvedDensity = TaskbarClockDensity.FullHorizontal;
    private TaskbarEdge _lastProbedEdge = TaskbarEdge.Bottom;
    private IntPtr _lastProbedTrayHwnd;
    private int _lastProbedTrayLeft;
    private int _lastProbedTrayTop;
    private int _lastProbedTrayWidth;
    private int _lastProbedTrayHeight;
    private int _lastProbedNotifyPrimaryEdge;
    private double _lastProbedScale;

    /// <summary>
    /// Raised on a background thread when the taskbar obstacle, SystemTray boundary,
    /// or free space next to app icons changes (e.g. DPI scale switch, Widgets toggle, or app icons added/removed).
    /// </summary>
    public event Action? ObstaclesChanged;

    public TaskbarPlacement ComputePlacement(
        double fullHorizontalWidthDip,
        int horizontalOffsetPx,
        IntPtr ownWindowHandle,
        IntPtr flyoutWindowHandle,
        double inlineFullWidthDip = 148.0)
    {
        IntPtr trayHwnd = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (trayHwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(trayHwnd))
        {
            return ComputeFallbackPlacement(fullHorizontalWidthDip, horizontalOffsetPx);
        }

        if (!NativeMethods.GetWindowRect(trayHwnd, out var trayRect) || trayRect.Width <= 0 || trayRect.Height <= 0)
        {
            return ComputeFallbackPlacement(fullHorizontalWidthDip, horizontalOffsetPx);
        }

        uint dpi = NativeMethods.GetDpiForWindow(trayHwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        // Primary monitor geometry (physical pixels)
        IntPtr hMon = NativeMethods.MonitorFromWindow(trayHwnd, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var monInfo = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        bool hasMon = NativeMethods.GetMonitorInfoW(hMon, ref monInfo);

        NativeMethods.RECT monRect = hasMon ? monInfo.rcMonitor : trayRect;
        var trayPx = new PixelRect(trayRect.Left, trayRect.Top, trayRect.Right, trayRect.Bottom);
        var monPx = new PixelRect(monRect.Left, monRect.Top, monRect.Right, monRect.Bottom);
        TaskbarEdge edge = DetectEdge(trayPx, monPx, hasMon);

        double taskbarLeftDip = trayRect.Left / scale;
        double taskbarTopDip = trayRect.Top / scale;
        double taskbarRightDip = trayRect.Right / scale;
        double taskbarBottomDip = trayRect.Bottom / scale;

        double monitorLeftDip = monRect.Left / scale;
        double monitorTopDip = monRect.Top / scale;
        double monitorRightDip = monRect.Right / scale;
        double monitorBottomDip = monRect.Bottom / scale;

        // If taskbar is auto-hidden off-screen along its docked edge, hide widget cleanly
        if (hasMon && IsTaskbarAutoHidden(edge, trayPx, monPx))
        {
            return CreateHiddenPlacement(
                edge, TaskbarClockDensity.HiddenNoSpace, trayHwnd,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip,
                scale);
        }

        // Hide ONLY when a real fullscreen game/video/presentation is active on the primary monitor
        if (IsRealFullscreenActive(monRect, hasMon, trayHwnd, ownWindowHandle, flyoutWindowHandle))
        {
            return CreateHiddenPlacement(
                edge, TaskbarClockDensity.HiddenNoSpace, trayHwnd,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip,
                scale);
        }

        IntPtr notifyHwnd = NativeMethods.FindWindowExW(trayHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        NativeMethods.RECT notifyRect = default;
        bool hasNotify = notifyHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(notifyHwnd, out notifyRect);

        bool isVertical = edge is TaskbarEdge.Left or TaskbarEdge.Right;
        if (isVertical)
        {
            return ComputeVerticalPlacement(
                edge, trayHwnd, notifyHwnd, hasNotify, notifyRect,
                trayRect, horizontalOffsetPx, ownWindowHandle, scale,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip);
        }

        return ComputeHorizontalPlacement(
            edge, trayHwnd, notifyHwnd, hasNotify, notifyRect,
            trayRect, fullHorizontalWidthDip, inlineFullWidthDip, horizontalOffsetPx, ownWindowHandle, scale,
            taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
            monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip);
    }

    public void InvalidateObstacleCache()
    {
        Volatile.Write(ref _lastProbeTickMs, 0);
        Volatile.Write(ref _shellActivityDirty, 1);
    }

    /// <summary>
    /// Marks shell/foreground state as changed (e.g. an app opened, closed, or focused) so the next
    /// taskbar check refreshes UIA button geometry after a gentle cooldown rather than polling every 2s while idle.
    /// </summary>
    public void NotifyShellActivity()
    {
        Volatile.Write(ref _shellActivityDirty, 1);
    }

    /// <summary>
    /// Detects which monitor edge the taskbar is docked to (Bottom, Top, Left, Right).
    /// </summary>
    public static TaskbarEdge DetectEdge(PixelRect trayRect, PixelRect monRect, bool hasMon)
    {
        if (trayRect.Width >= trayRect.Height)
        {
            if (hasMon)
            {
                int trayCenterY = trayRect.Top + trayRect.Height / 2;
                int monCenterY = monRect.Top + monRect.Height / 2;
                return trayCenterY < monCenterY ? TaskbarEdge.Top : TaskbarEdge.Bottom;
            }
            return trayRect.Top <= 16 ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        }
        else
        {
            if (hasMon)
            {
                int trayCenterX = trayRect.Left + trayRect.Width / 2;
                int monCenterX = monRect.Left + monRect.Width / 2;
                return trayCenterX < monCenterX ? TaskbarEdge.Left : TaskbarEdge.Right;
            }
            return trayRect.Left <= 16 ? TaskbarEdge.Left : TaskbarEdge.Right;
        }
    }

    public static bool IsTaskbarAutoHidden(TaskbarEdge edge, PixelRect trayRect, PixelRect monRect)
    {
        return edge switch
        {
            TaskbarEdge.Bottom => trayRect.Top >= monRect.Bottom - 4,
            TaskbarEdge.Top => trayRect.Bottom <= monRect.Top + 4,
            TaskbarEdge.Left => trayRect.Right <= monRect.Left + 4,
            TaskbarEdge.Right => trayRect.Left >= monRect.Right - 4,
            _ => false
        };
    }

    /// <summary>
    /// Resolves horizontal taskbar anchor (SystemTray + right-side shell widgets) AND rightmost user app/nav button edge.
    /// </summary>
    public static TaskbarSpaceMetrics ComputeHorizontalSpaceMetrics(
        int notifyLeftPx,
        int taskbarLeftPx,
        int taskbarWidthPx,
        double scale,
        IReadOnlyList<TaskbarShellButton> buttons)
    {
        if (buttons.Count == 0 || taskbarWidthPx <= 0)
            return new TaskbarSpaceMetrics(notifyLeftPx, taskbarLeftPx, false);

        int rightTrayZoneStartPx = taskbarLeftPx + (int)(taskbarWidthPx * 0.35);
        int farLeftExclusionPx = taskbarLeftPx + (int)Math.Round(48 * scale);
        int maxContiguousGapPx = (int)Math.Round(56 * scale);
        int maxRightSlackPx = (int)Math.Round(48 * scale);

        // Step 1: Establish true left edge of the System Tray (including XAML SystemTray.NormalButton chevron!)
        int anchor = notifyLeftPx;
        for (int i = 0; i < buttons.Count; i++)
        {
            TaskbarShellButton b = buttons[i];
            if (b.RightPx <= b.LeftPx) continue;
            if (b.LeftPx < rightTrayZoneStartPx) continue;
            if (!IsSystemTrayButton(b.AutomationId, b.ClassName)) continue;

            if (b.LeftPx < anchor)
                anchor = b.LeftPx;
        }

        // Step 2: Step left past contiguous right-side shell widgets (Weather/Widgets in left-aligned mode, Copilot, etc.)
        var widgets = new List<TaskbarShellButton>(4);
        for (int i = 0; i < buttons.Count; i++)
        {
            TaskbarShellButton b = buttons[i];
            if (b.RightPx <= b.LeftPx) continue;
            if (b.LeftPx <= farLeftExclusionPx) continue;
            if (b.LeftPx >= anchor) continue;
            if (b.RightPx > anchor + maxRightSlackPx) continue;
            if (!IsShellWidgetObstacle(b.AutomationId, b.ClassName)) continue;

            widgets.Add(b);
        }

        if (widgets.Count > 0)
        {
            widgets.Sort((a, b) => b.RightPx.CompareTo(a.RightPx));
            for (int i = 0; i < widgets.Count; i++)
            {
                TaskbarShellButton w = widgets[i];
                int gap = anchor - w.RightPx;
                if (gap <= maxContiguousGapPx && w.LeftPx < anchor)
                {
                    anchor = w.LeftPx;
                }
            }
        }

        // Step 3: Measure rightmost user app/navigation/overflow button to detect crowded high-DPI / small screens!
        int contentEndPx = taskbarLeftPx;
        bool hasContent = false;
        int contentTolerancePx = (int)Math.Round(12 * scale);

        for (int i = 0; i < buttons.Count; i++)
        {
            TaskbarShellButton b = buttons[i];
            if (b.RightPx <= b.LeftPx) continue;
            if (!IsUserAppOrNavButton(b.AutomationId, b.ClassName)) continue;
            if (b.RightPx > anchor + contentTolerancePx) continue;

            if (!hasContent || b.RightPx > contentEndPx)
            {
                contentEndPx = b.RightPx;
                hasContent = true;
            }
        }

        return new TaskbarSpaceMetrics(anchor, contentEndPx, hasContent);
    }

    /// <summary>
    /// Backward-compatible wrapper returning only the horizontal right-side anchor edge.
    /// </summary>
    public static int ComputeAdjustedAnchorRightPx(
        int notifyLeftPx,
        int taskbarLeftPx,
        int taskbarWidthPx,
        double scale,
        IReadOnlyList<TaskbarShellButton> buttons)
        => ComputeHorizontalSpaceMetrics(notifyLeftPx, taskbarLeftPx, taskbarWidthPx, scale, buttons).AnchorEndPx;

    /// <summary>
    /// Resolves vertical taskbar anchor (SystemTray + bottom-side widgets) AND bottommost user app/nav button edge.
    /// </summary>
    public static TaskbarSpaceMetrics ComputeVerticalSpaceMetrics(
        int notifyTopPx,
        int taskbarTopPx,
        int taskbarHeightPx,
        double scale,
        IReadOnlyList<TaskbarShellButton> buttons)
    {
        if (buttons.Count == 0 || taskbarHeightPx <= 0)
            return new TaskbarSpaceMetrics(notifyTopPx, taskbarTopPx, false);

        int lowerTrayZoneStartPx = taskbarTopPx + (int)(taskbarHeightPx * 0.30);
        int farTopExclusionPx = taskbarTopPx + (int)Math.Round(64 * scale);
        int maxContiguousGapPx = (int)Math.Round(56 * scale);
        int maxBottomSlackPx = (int)Math.Round(48 * scale);

        // Step 1: Establish true top edge of vertical System Tray (above Show Hidden Icons chevron)
        int anchor = notifyTopPx;
        for (int i = 0; i < buttons.Count; i++)
        {
            TaskbarShellButton b = buttons[i];
            if (b.BottomPx <= b.TopPx) continue;
            if (b.TopPx < lowerTrayZoneStartPx) continue;
            if (!IsSystemTrayButton(b.AutomationId, b.ClassName)) continue;

            if (b.TopPx < anchor)
                anchor = b.TopPx;
        }

        // Step 2: Step up past any contiguous shell widget directly above System Tray
        var widgets = new List<TaskbarShellButton>(4);
        for (int i = 0; i < buttons.Count; i++)
        {
            TaskbarShellButton b = buttons[i];
            if (b.BottomPx <= b.TopPx) continue;
            if (b.TopPx <= farTopExclusionPx) continue;
            if (b.TopPx >= anchor) continue;
            if (b.BottomPx > anchor + maxBottomSlackPx) continue;
            if (!IsShellWidgetObstacle(b.AutomationId, b.ClassName)) continue;

            widgets.Add(b);
        }

        if (widgets.Count > 0)
        {
            widgets.Sort((a, b) => b.BottomPx.CompareTo(a.BottomPx));
            for (int i = 0; i < widgets.Count; i++)
            {
                TaskbarShellButton w = widgets[i];
                int gap = anchor - w.BottomPx;
                if (gap <= maxContiguousGapPx && w.TopPx < anchor)
                {
                    anchor = w.TopPx;
                }
            }
        }

        // Step 3: Measure bottommost user app/navigation button so vertical taskbars never overlap apps
        int contentEndPx = taskbarTopPx;
        bool hasContent = false;
        int contentTolerancePx = (int)Math.Round(12 * scale);

        for (int i = 0; i < buttons.Count; i++)
        {
            TaskbarShellButton b = buttons[i];
            if (b.BottomPx <= b.TopPx) continue;
            if (!IsUserAppOrNavButton(b.AutomationId, b.ClassName)) continue;
            if (b.BottomPx > anchor + contentTolerancePx) continue;

            if (!hasContent || b.BottomPx > contentEndPx)
            {
                contentEndPx = b.BottomPx;
                hasContent = true;
            }
        }

        return new TaskbarSpaceMetrics(anchor, contentEndPx, hasContent);
    }

    /// <summary>
    /// Backward-compatible wrapper returning only the vertical bottom-side anchor edge.
    /// </summary>
    public static int ComputeAdjustedAnchorBottomPx(
        int notifyTopPx,
        int taskbarTopPx,
        int taskbarHeightPx,
        double scale,
        IReadOnlyList<TaskbarShellButton> buttons)
        => ComputeVerticalSpaceMetrics(notifyTopPx, taskbarTopPx, taskbarHeightPx, scale, buttons).AnchorEndPx;

    /// <summary>
    /// Pure, hysteresis-stabilized horizontal density chooser (defaulting to standard Windows 11 48 DIP taskbar height).
    /// </summary>
    public static TaskbarClockDensity ResolveHorizontalDensity(
        double availableGapDip,
        bool hasContentBound,
        double fullWidthDip,
        int horizontalOffsetDip,
        TaskbarClockDensity previousDensity)
        => ResolveHorizontalDensity(
            availableGapDip,
            hasContentBound,
            fullWidthDip,
            horizontalOffsetDip,
            taskbarHeightDip: 48.0,
            previousDensity);

    /// <summary>
    /// Pure, height-aware &amp; hysteresis-stabilized horizontal density chooser:
    /// - Short taskbars (&lt;= 36.5 DIPs, e.g. Windows 10 30px Small Taskbar): InlineFull -> InlineCompact -> InlineTimeOnly -> HiddenNoSpace
    /// - Medium taskbars (37..43.5 DIPs, e.g. Windows 10 40px): MediumHorizontal -> CompactHorizontal -> HiddenNoSpace
    /// - Standard taskbars (&gt;= 44 DIPs, e.g. Windows 11 48px): FullHorizontal -> CompactHorizontal -> HiddenNoSpace
    /// </summary>
    public static TaskbarClockDensity ResolveHorizontalDensity(
        double availableGapDip,
        bool hasContentBound,
        double fullWidthDip,
        int horizontalOffsetDip,
        double taskbarHeightDip,
        TaskbarClockDensity previousDensity)
    {
        bool isShortBar = taskbarHeightDip > 0 && taskbarHeightDip <= ShortTaskbarMaxHeightDip;
        if (isShortBar)
        {
            if (!hasContentBound)
                return TaskbarClockDensity.InlineFullHorizontal;

            if (previousDensity == TaskbarClockDensity.HiddenNoSpace)
            {
                if (availableGapDip < CompactHorizontalMinGapDip + 6.0)
                    return TaskbarClockDensity.HiddenNoSpace;
            }
            else if (availableGapDip < CompactHorizontalMinGapDip)
            {
                return TaskbarClockDensity.HiddenNoSpace;
            }

            double inlineFullNeeded = Math.Max(118.0, fullWidthDip) + Math.Max(0, horizontalOffsetDip) + 6.0;
            double inlineCompactNeeded = InlineCompactEstimatedWidthDip + Math.Min(Math.Max(0, horizontalOffsetDip), 4) + 4.0;

            if (previousDensity == TaskbarClockDensity.InlineTimeOnlyHorizontal)
            {
                if (availableGapDip < inlineCompactNeeded + 8.0)
                    return TaskbarClockDensity.InlineTimeOnlyHorizontal;
            }
            else if (availableGapDip < inlineCompactNeeded)
            {
                return TaskbarClockDensity.InlineTimeOnlyHorizontal;
            }

            if (previousDensity == TaskbarClockDensity.InlineCompactHorizontal)
            {
                return availableGapDip >= inlineFullNeeded + 8.0
                    ? TaskbarClockDensity.InlineFullHorizontal
                    : TaskbarClockDensity.InlineCompactHorizontal;
            }

            return availableGapDip >= inlineFullNeeded
                ? TaskbarClockDensity.InlineFullHorizontal
                : TaskbarClockDensity.InlineCompactHorizontal;
        }

        TaskbarClockDensity fullMode = taskbarHeightDip > 0 && taskbarHeightDip <= MediumTaskbarMaxHeightDip
            ? TaskbarClockDensity.MediumHorizontal
            : TaskbarClockDensity.FullHorizontal;

        if (!hasContentBound)
            return fullMode;

        double fullNeededDip = Math.Max(78.0, fullWidthDip) + Math.Max(0, horizontalOffsetDip) + 6.0;

        if (previousDensity == TaskbarClockDensity.HiddenNoSpace)
        {
            if (availableGapDip < CompactHorizontalMinGapDip + 6.0)
                return TaskbarClockDensity.HiddenNoSpace;
        }
        else if (availableGapDip < CompactHorizontalMinGapDip)
        {
            return TaskbarClockDensity.HiddenNoSpace;
        }

        if (previousDensity == TaskbarClockDensity.CompactHorizontal)
        {
            return availableGapDip >= fullNeededDip + 8.0
                ? fullMode
                : TaskbarClockDensity.CompactHorizontal;
        }

        return availableGapDip >= fullNeededDip
            ? fullMode
            : TaskbarClockDensity.CompactHorizontal;
    }

    public static double ComputeHorizontalWidgetHeightDip(double taskbarHeightDip)
    {
        if (taskbarHeightDip <= 0)
            return 40.0;

        if (taskbarHeightDip <= ShortTaskbarMaxHeightDip)
            return Math.Max(22.0, Math.Min(32.0, taskbarHeightDip - 4.0));

        if (taskbarHeightDip <= MediumTaskbarMaxHeightDip)
            return Math.Max(32.0, taskbarHeightDip - 4.0);

        return Math.Max(36.0, Math.Min(46.0, taskbarHeightDip - 6.0));
    }

    /// <summary>
    /// Pure, hysteresis-stabilized vertical density chooser.
    /// </summary>
    public static TaskbarClockDensity ResolveVerticalDensity(
        double availableGapDip,
        bool hasContentBound,
        double taskbarWidthDip,
        TaskbarClockDensity previousDensity)
    {
        if (hasContentBound)
        {
            double minNeeded = previousDensity == TaskbarClockDensity.HiddenNoSpace
                ? VerticalMinGapDip + 6.0
                : VerticalMinGapDip;
            if (availableGapDip < minNeeded)
                return TaskbarClockDensity.HiddenNoSpace;
        }

        return taskbarWidthDip < CompactVerticalThresholdDip
            ? TaskbarClockDensity.CompactVertical
            : TaskbarClockDensity.FullVertical;
    }

    public static bool IsSystemTrayButton(string automationId, string className)
    {
        if (IsUserAppOrNavButton(automationId, className))
            return false;

        return className.StartsWith("SystemTray.", StringComparison.OrdinalIgnoreCase) ||
               automationId.Equals("SystemTrayIcon", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsShellWidgetObstacle(string automationId, string className)
    {
        if (IsUserAppOrNavButton(automationId, className))
            return false;

        return automationId.Equals("WidgetsButton", StringComparison.OrdinalIgnoreCase) ||
               automationId.Contains("Widget", StringComparison.OrdinalIgnoreCase) ||
               automationId.Contains("Copilot", StringComparison.OrdinalIgnoreCase) ||
               automationId.Contains("NewsAndInterests", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUserAppOrNavButton(string automationId, string className)
    {
        // Catches pinned/running apps AND Windows 11's Taskbar Overflow ("...") button!
        if (className.Contains("TaskList", StringComparison.OrdinalIgnoreCase))
            return true;
        if (automationId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
            return true;
        if (automationId is "StartButton" or "SearchButton" or "TaskViewButton" or "OverflowButton")
            return true;
        return false;
    }

    private TaskbarPlacement ComputeHorizontalPlacement(
        TaskbarEdge edge,
        IntPtr trayHwnd,
        IntPtr notifyHwnd,
        bool hasNotify,
        NativeMethods.RECT notifyRect,
        NativeMethods.RECT trayRect,
        double fullHorizontalWidthDip,
        double inlineFullWidthDip,
        int horizontalOffsetPx,
        IntPtr ownWindowHandle,
        double scale,
        double taskbarLeftDip,
        double taskbarTopDip,
        double taskbarRightDip,
        double taskbarBottomDip,
        double monitorLeftDip,
        double monitorTopDip,
        double monitorRightDip,
        double monitorBottomDip)
    {
        int notifyLeftPx = hasNotify && notifyRect.Width > 20
            ? notifyRect.Left
            : trayRect.Right - (int)Math.Round(180 * scale);

        ScheduleObstacleProbeIfNeeded(edge, trayHwnd, trayRect, notifyLeftPx, scale);

        int anchorRightPx = notifyLeftPx;
        int contentEndPx = trayRect.Left;
        bool hasContentBound = false;

        CachedSpaceState? cached = Volatile.Read(ref _cachedSpace);
        if (cached is not null && cached.Edge == edge && cached.TrayHwnd == trayHwnd)
        {
            if (cached.Metrics.AnchorEndPx < anchorRightPx &&
                cached.Metrics.AnchorEndPx > trayRect.Left + (int)(trayRect.Width * 0.25))
            {
                anchorRightPx = cached.Metrics.AnchorEndPx;
            }
            if (cached.Metrics.HasContentBound)
            {
                contentEndPx = cached.Metrics.ContentEndPx;
                hasContentBound = true;
            }
        }

        double taskbarHeightDip = trayRect.Height / scale;
        bool isShortBar = taskbarHeightDip > 0 && taskbarHeightDip <= ShortTaskbarMaxHeightDip;
        double activeFullWidthDip = isShortBar ? inlineFullWidthDip : fullHorizontalWidthDip;

        double availableGapDip = (anchorRightPx - contentEndPx) / scale;
        TaskbarClockDensity prevDensity = _lastResolvedDensity;
        TaskbarClockDensity density = ResolveHorizontalDensity(
            availableGapDip,
            hasContentBound,
            activeFullWidthDip,
            horizontalOffsetPx,
            taskbarHeightDip,
            prevDensity);
        _lastResolvedDensity = density;

        if (density == TaskbarClockDensity.HiddenNoSpace)
        {
            return CreateHiddenPlacement(
                edge, density, trayHwnd,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip,
                scale);
        }

        int effectiveOffsetDip = density is TaskbarClockDensity.CompactHorizontal or TaskbarClockDensity.InlineTimeOnlyHorizontal
            ? Math.Min(horizontalOffsetPx, 2)
            : horizontalOffsetPx;
        int offsetScaled = (int)Math.Round(effectiveOffsetDip * scale);

        // Use real Win32 physical window width when visible in the same density mode for 0px rounding error across all DPI scales!
        int widgetWidthPx = 0;
        if (ownWindowHandle != IntPtr.Zero &&
            NativeMethods.IsWindowVisible(ownWindowHandle) &&
            density == prevDensity &&
            NativeMethods.GetWindowRect(ownWindowHandle, out var ownRect) &&
            ownRect.Width > (int)(32 * scale))
        {
            widgetWidthPx = ownRect.Width;
        }
        else
        {
            double estWidthDip = density switch
            {
                TaskbarClockDensity.InlineFullHorizontal => Math.Max(118.0, inlineFullWidthDip),
                TaskbarClockDensity.InlineCompactHorizontal => InlineCompactEstimatedWidthDip,
                TaskbarClockDensity.InlineTimeOnlyHorizontal => InlineTimeOnlyEstimatedWidthDip,
                TaskbarClockDensity.CompactHorizontal => CompactHorizontalEstimatedWidthDip,
                _ => Math.Max(78.0, fullHorizontalWidthDip)
            };
            widgetWidthPx = (int)Math.Round(estWidthDip * scale);
        }

        int leftPx = anchorRightPx - offsetScaled - widgetWidthPx;

        // Clamp cleanly to stay right of app buttons (if in Compact mode) and inside taskbar bounds
        int minLeftPx = trayRect.Left + (int)Math.Round(6 * scale);
        if (hasContentBound)
        {
            int afterAppsPx = contentEndPx + (int)Math.Round(2 * scale);
            if (afterAppsPx > minLeftPx && afterAppsPx + widgetWidthPx <= anchorRightPx)
                minLeftPx = afterAppsPx;
        }
        if (leftPx < minLeftPx) leftPx = minLeftPx;
        if (leftPx + widgetWidthPx > trayRect.Right) leftPx = trayRect.Right - widgetWidthPx;

        double widgetHeightDip = ComputeHorizontalWidgetHeightDip(taskbarHeightDip);
        int widgetHeightPx = (int)Math.Round(widgetHeightDip * scale);
        int topPx = trayRect.Top + (trayRect.Height - widgetHeightPx) / 2;

        return new TaskbarPlacement(
            ShouldBeVisible: true,
            Edge: edge,
            Density: density,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: notifyHwnd,
            LeftPx: leftPx,
            TopPx: topPx,
            LeftDip: leftPx / scale,
            TopDip: topPx / scale,
            WidthDip: 0,
            HeightDip: widgetHeightDip,
            TaskbarLeftDip: taskbarLeftDip,
            TaskbarTopDip: taskbarTopDip,
            TaskbarRightDip: taskbarRightDip,
            TaskbarBottomDip: taskbarBottomDip,
            MonitorLeftDip: monitorLeftDip,
            MonitorTopDip: monitorTopDip,
            MonitorRightDip: monitorRightDip,
            MonitorBottomDip: monitorBottomDip,
            DpiScale: scale);
    }

    private TaskbarPlacement ComputeVerticalPlacement(
        TaskbarEdge edge,
        IntPtr trayHwnd,
        IntPtr notifyHwnd,
        bool hasNotify,
        NativeMethods.RECT notifyRect,
        NativeMethods.RECT trayRect,
        int horizontalOffsetPx,
        IntPtr ownWindowHandle,
        double scale,
        double taskbarLeftDip,
        double taskbarTopDip,
        double taskbarRightDip,
        double taskbarBottomDip,
        double monitorLeftDip,
        double monitorTopDip,
        double monitorRightDip,
        double monitorBottomDip)
    {
        int notifyTopPx = hasNotify && notifyRect.Height > 20 && notifyRect.Top > trayRect.Top + trayRect.Height / 4
            ? notifyRect.Top
            : trayRect.Bottom - (int)Math.Round(240 * scale);

        ScheduleObstacleProbeIfNeeded(edge, trayHwnd, trayRect, notifyTopPx, scale);

        int anchorBottomPx = notifyTopPx;
        int contentEndPx = trayRect.Top;
        bool hasContentBound = false;

        CachedSpaceState? cached = Volatile.Read(ref _cachedSpace);
        if (cached is not null && cached.Edge == edge && cached.TrayHwnd == trayHwnd)
        {
            if (cached.Metrics.AnchorEndPx < anchorBottomPx &&
                cached.Metrics.AnchorEndPx > trayRect.Top + (int)(trayRect.Height * 0.20))
            {
                anchorBottomPx = cached.Metrics.AnchorEndPx;
            }
            if (cached.Metrics.HasContentBound)
            {
                contentEndPx = cached.Metrics.ContentEndPx;
                hasContentBound = true;
            }
        }

        double taskbarWidthDip = trayRect.Width / scale;
        double availableGapDip = (anchorBottomPx - contentEndPx) / scale;
        TaskbarClockDensity density = ResolveVerticalDensity(
            availableGapDip,
            hasContentBound,
            taskbarWidthDip,
            _lastResolvedDensity);
        _lastResolvedDensity = density;

        if (density == TaskbarClockDensity.HiddenNoSpace)
        {
            return CreateHiddenPlacement(
                edge, density, trayHwnd,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip,
                scale);
        }

        bool isCompactVertical = density == TaskbarClockDensity.CompactVertical;
        double widgetWidthDip = Math.Max(40, taskbarWidthDip - 4);
        double widgetHeightDip = isCompactVertical ? 38 : 40;

        int widgetWidthPx = (int)Math.Round(widgetWidthDip * scale);
        int widgetHeightPx = (int)Math.Round(widgetHeightDip * scale);
        if (ownWindowHandle != IntPtr.Zero &&
            NativeMethods.IsWindowVisible(ownWindowHandle) &&
            NativeMethods.GetWindowRect(ownWindowHandle, out var ownRect) &&
            ownRect.Width > (int)(32 * scale) &&
            ownRect.Height > (int)(26 * scale))
        {
            widgetWidthPx = ownRect.Width;
            widgetHeightPx = ownRect.Height;
        }

        int leftPx = trayRect.Left + (trayRect.Width - widgetWidthPx) / 2;
        int gapScaled = (int)Math.Round(Math.Max(2, horizontalOffsetPx) * scale);
        int topPx = anchorBottomPx - gapScaled - widgetHeightPx;

        int minTopPx = trayRect.Top + (int)Math.Round(8 * scale);
        if (topPx < minTopPx) topPx = minTopPx;
        if (topPx + widgetHeightPx > trayRect.Bottom) topPx = trayRect.Bottom - widgetHeightPx;

        return new TaskbarPlacement(
            ShouldBeVisible: true,
            Edge: edge,
            Density: density,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: notifyHwnd,
            LeftPx: leftPx,
            TopPx: topPx,
            LeftDip: leftPx / scale,
            TopDip: topPx / scale,
            WidthDip: widgetWidthDip,
            HeightDip: widgetHeightDip,
            TaskbarLeftDip: taskbarLeftDip,
            TaskbarTopDip: taskbarTopDip,
            TaskbarRightDip: taskbarRightDip,
            TaskbarBottomDip: taskbarBottomDip,
            MonitorLeftDip: monitorLeftDip,
            MonitorTopDip: monitorTopDip,
            MonitorRightDip: monitorRightDip,
            MonitorBottomDip: monitorBottomDip,
            DpiScale: scale);
    }

    private void ScheduleObstacleProbeIfNeeded(
        TaskbarEdge edge,
        IntPtr trayHwnd,
        NativeMethods.RECT trayRect,
        int notifyPrimaryEdgePx,
        double scale)
    {
        long nowMs = Environment.TickCount64;
        bool edgeOrDpiChanged = edge != _lastProbedEdge ||
                                trayHwnd != _lastProbedTrayHwnd ||
                                Math.Abs(scale - _lastProbedScale) > 0.01;
        bool geometryChanged = edgeOrDpiChanged ||
                               trayRect.Left != _lastProbedTrayLeft ||
                               trayRect.Top != _lastProbedTrayTop ||
                               trayRect.Width != _lastProbedTrayWidth ||
                               trayRect.Height != _lastProbedTrayHeight ||
                               notifyPrimaryEdgePx != _lastProbedNotifyPrimaryEdge;

        // Immediately discard stale cache when taskbar moves edge or monitor scale changes
        if (edgeOrDpiChanged)
            Volatile.Write(ref _cachedSpace, null);

        bool hasShellActivity = Volatile.Read(ref _shellActivityDirty) != 0;
        long elapsedMs = nowMs - Volatile.Read(ref _lastProbeTickMs);
        int refreshIntervalMs = hasShellActivity ? ActiveObstacleCooldownMs : IdleObstacleRefreshIntervalMs;

        if (!geometryChanged && elapsedMs < refreshIntervalMs)
            return;

        if (Interlocked.CompareExchange(ref _probeRunning, 1, 0) != 0)
            return;

        Volatile.Write(ref _shellActivityDirty, 0);
        _lastProbedEdge = edge;
        _lastProbedTrayHwnd = trayHwnd;
        _lastProbedTrayLeft = trayRect.Left;
        _lastProbedTrayTop = trayRect.Top;
        _lastProbedTrayWidth = trayRect.Width;
        _lastProbedTrayHeight = trayRect.Height;
        _lastProbedNotifyPrimaryEdge = notifyPrimaryEdgePx;
        _lastProbedScale = scale;
        Volatile.Write(ref _lastProbeTickMs, nowMs);

        // Per Microsoft UIA guidelines, always run cross-process UIA queries on an MTA background thread
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var buttons = QueryTaskbarShellButtons(trayHwnd);
                TaskbarSpaceMetrics metrics = edge is TaskbarEdge.Left or TaskbarEdge.Right
                    ? ComputeVerticalSpaceMetrics(notifyPrimaryEdgePx, trayRect.Top, trayRect.Height, scale, buttons)
                    : ComputeHorizontalSpaceMetrics(notifyPrimaryEdgePx, trayRect.Left, trayRect.Width, scale, buttons);

                var next = new CachedSpaceState(edge, trayHwnd, metrics);
                CachedSpaceState? prev = Interlocked.Exchange(ref _cachedSpace, next);
                if (!Equals(prev, next))
                    ObstaclesChanged?.Invoke();
            }
            catch
            {
                // Keep resilient last known value if Explorer is restarting or UIA is temporarily unavailable
            }
            finally
            {
                Volatile.Write(ref _probeRunning, 0);
            }
        });
    }

    private static List<TaskbarShellButton> QueryTaskbarShellButtons(IntPtr trayHwnd)
    {
        var list = new List<TaskbarShellButton>(20);
        AutomationElement? taskbar = AutomationElement.FromHandle(trayHwnd);
        if (taskbar is null) return list;

        var cacheRequest = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.None
        };
        cacheRequest.Add(AutomationElement.AutomationIdProperty);
        cacheRequest.Add(AutomationElement.ClassNameProperty);
        cacheRequest.Add(AutomationElement.BoundingRectangleProperty);
        cacheRequest.Add(AutomationElement.IsOffscreenProperty);

        using (cacheRequest.Activate())
        {
            AutomationElementCollection buttons = taskbar.FindAll(TreeScope.Descendants, TaskbarButtonCondition);
            if (buttons is null) return list;

            for (int i = 0; i < buttons.Count; i++)
            {
                try
                {
                    AutomationElement btn = buttons[i];
                    if (btn.Cached.IsOffscreen) continue;

                    Rect r = btn.Cached.BoundingRectangle;
                    if (r.IsEmpty || double.IsInfinity(r.Left) || r.Width <= 2 || r.Height <= 2) continue;

                    list.Add(new TaskbarShellButton(
                        btn.Cached.AutomationId ?? "",
                        btn.Cached.ClassName ?? "",
                        (int)Math.Floor(r.Left),
                        (int)Math.Floor(r.Top),
                        (int)Math.Ceiling(r.Right),
                        (int)Math.Ceiling(r.Bottom)));
                }
                catch
                {
                    // Skip transient elements during taskbar animations
                }
            }
        }

        return list;
    }

    private static TaskbarPlacement CreateHiddenPlacement(
        TaskbarEdge edge,
        TaskbarClockDensity density,
        IntPtr trayHwnd,
        double taskbarLeftDip,
        double taskbarTopDip,
        double taskbarRightDip,
        double taskbarBottomDip,
        double monitorLeftDip,
        double monitorTopDip,
        double monitorRightDip,
        double monitorBottomDip,
        double scale)
    {
        return new TaskbarPlacement(
            ShouldBeVisible: false,
            Edge: edge,
            Density: density,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: IntPtr.Zero,
            LeftPx: 0,
            TopPx: 0,
            LeftDip: 0,
            TopDip: 0,
            WidthDip: 0,
            HeightDip: 0,
            TaskbarLeftDip: taskbarLeftDip,
            TaskbarTopDip: taskbarTopDip,
            TaskbarRightDip: taskbarRightDip,
            TaskbarBottomDip: taskbarBottomDip,
            MonitorLeftDip: monitorLeftDip,
            MonitorTopDip: monitorTopDip,
            MonitorRightDip: monitorRightDip,
            MonitorBottomDip: monitorBottomDip,
            DpiScale: scale);
    }

    private static TaskbarPlacement ComputeFallbackPlacement(double widgetWidthDip, int horizontalOffsetPx)
    {
        Rect work = SystemParameters.WorkArea;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double screenW = SystemParameters.PrimaryScreenWidth;
        double taskbarH = Math.Max(40, screenH - work.Bottom);
        double widgetH = Math.Max(32, Math.Min(46, taskbarH - 6));
        double top = work.Bottom + (taskbarH - widgetH) / 2.0;
        double left = Math.Max(8, screenW - 180 - horizontalOffsetPx - widgetWidthDip);
        return new TaskbarPlacement(
            ShouldBeVisible: true,
            Edge: TaskbarEdge.Bottom,
            Density: TaskbarClockDensity.FullHorizontal,
            TaskbarHwnd: IntPtr.Zero,
            TrayNotifyHwnd: IntPtr.Zero,
            LeftPx: (int)Math.Round(left),
            TopPx: (int)Math.Round(top),
            LeftDip: left,
            TopDip: top,
            WidthDip: 0,
            HeightDip: widgetH,
            TaskbarLeftDip: 0,
            TaskbarTopDip: work.Bottom,
            TaskbarRightDip: screenW,
            TaskbarBottomDip: screenH,
            MonitorLeftDip: 0,
            MonitorTopDip: 0,
            MonitorRightDip: screenW,
            MonitorBottomDip: screenH,
            DpiScale: 1.0);
    }

    private static bool IsRealFullscreenActive(
        NativeMethods.RECT monRect,
        bool hasMon,
        IntPtr trayHwnd,
        IntPtr ownWindowHandle,
        IntPtr flyoutWindowHandle)
    {
        // 1. Direct3D fullscreen or presentation mode
        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
        {
            if (state is NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                return true;
            }
        }

        // 2. Windows 10/11 strips WS_EX_TOPMOST from Shell_TrayWnd whenever a real fullscreen app runs!
        int trayExStyle = NativeMethods.GetWindowLongW(trayHwnd, NativeMethods.GWL_EXSTYLE);
        if ((trayExStyle & NativeMethods.WS_EX_TOPMOST) == 0)
        {
            return true;
        }

        if (!hasMon) return false;

        // 3. Only treat foreground window as fullscreen if it is NOT a shell UI window AND is actually ABOVE the taskbar
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == trayHwnd || fg == ownWindowHandle || fg == flyoutWindowHandle)
            return false;

        string cls = NativeMethods.GetWindowClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "NotifyIconOverflowWindow"
            or "XamlExplorerHostIslandWindow" or "TopLevelWindowForOverflowXamlIsland"
            or "Shell_InputSwitchTopLevelWindow" or "TaskListThumbnailWnd"
            or "MultitaskingViewFrame" or "ForegroundStaging")
        {
            return false;
        }

        if (!NativeMethods.IsWindowAbove(fg, trayHwnd))
            return false;

        if (NativeMethods.GetWindowRect(fg, out var fgRect))
        {
            return fgRect.Left <= monRect.Left &&
                   fgRect.Top <= monRect.Top &&
                   fgRect.Right >= monRect.Right &&
                   fgRect.Bottom >= monRect.Bottom;
        }

        return false;
    }
}
