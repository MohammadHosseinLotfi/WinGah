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

public readonly record struct TaskbarPlacement(
    bool ShouldBeVisible,
    TaskbarEdge Edge,
    bool IsCompactVertical,
    IntPtr TaskbarHwnd,
    IntPtr TrayNotifyHwnd,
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
    double DpiScale);

public sealed class TaskbarPositionService
{
    private const int ObstacleRefreshIntervalMs = 2500;
    private const double CompactVerticalThresholdDip = 82.0;

    private sealed record CachedObstacleAnchor(TaskbarEdge Edge, IntPtr TrayHwnd, int AnchorPx);

    private int _probeRunning;
    private long _lastProbeTickMs;
    private CachedObstacleAnchor? _cachedAnchor;
    private TaskbarEdge _lastProbedEdge = TaskbarEdge.Bottom;
    private IntPtr _lastProbedTrayHwnd;
    private int _lastProbedTrayLeft;
    private int _lastProbedTrayTop;
    private int _lastProbedTrayWidth;
    private int _lastProbedTrayHeight;
    private int _lastProbedNotifyPrimaryEdge;

    /// <summary>
    /// Raised on a background thread when the taskbar obstacle / SystemTray boundary changes
    /// (e.g. Windows 11 Weather/Widgets button appears, resizes, moves, or XAML Show Hidden Icons shifts).
    /// </summary>
    public event Action? ObstaclesChanged;

    public TaskbarPlacement ComputePlacement(double widgetWidthDip, int horizontalOffsetPx, IntPtr ownWindowHandle, IntPtr flyoutWindowHandle)
    {
        IntPtr trayHwnd = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (trayHwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(trayHwnd))
        {
            return ComputeFallbackPlacement(widgetWidthDip, horizontalOffsetPx);
        }

        if (!NativeMethods.GetWindowRect(trayHwnd, out var trayRect) || trayRect.Width <= 0 || trayRect.Height <= 0)
        {
            return ComputeFallbackPlacement(widgetWidthDip, horizontalOffsetPx);
        }

        uint dpi = NativeMethods.GetDpiForWindow(trayHwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        // Primary monitor geometry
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
                edge, trayHwnd,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip,
                scale);
        }

        // Hide ONLY when a real fullscreen game/video/presentation is active on the primary monitor
        if (IsRealFullscreenActive(monRect, hasMon, trayHwnd, ownWindowHandle, flyoutWindowHandle))
        {
            return CreateHiddenPlacement(
                edge, trayHwnd,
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
                trayRect, horizontalOffsetPx, scale,
                taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
                monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip);
        }

        return ComputeHorizontalPlacement(
            edge, trayHwnd, notifyHwnd, hasNotify, notifyRect,
            trayRect, widgetWidthDip, horizontalOffsetPx, scale,
            taskbarLeftDip, taskbarTopDip, taskbarRightDip, taskbarBottomDip,
            monitorLeftDip, monitorTopDip, monitorRightDip, monitorBottomDip);
    }

    public void InvalidateObstacleCache()
    {
        Volatile.Write(ref _lastProbeTickMs, 0);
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
    /// Pure, deterministic horizontal taskbar right-anchor resolver (Bottom & Top taskbars):
    /// 1) Tightens <paramref name="notifyLeftPx"/> to include any XAML SystemTray.* buttons
    ///    (fixing Top/Win11 taskbars where Show Hidden Icons chevron extends left of legacy TrayNotifyWnd).
    /// 2) Steps left past contiguous right-side Windows shell widgets (e.g. left-aligned Weather/Widgets, Copilot)
    ///    while ignoring far-left Widgets (centered taskbar) and all user pinned/open app buttons.
    /// </summary>
    public static int ComputeAdjustedAnchorRightPx(
        int notifyLeftPx,
        int taskbarLeftPx,
        int taskbarWidthPx,
        double scale,
        IReadOnlyList<TaskbarShellButton> buttons)
    {
        if (buttons.Count == 0 || taskbarWidthPx <= 0)
            return notifyLeftPx;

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

        if (widgets.Count == 0)
            return anchor;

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

        return anchor;
    }

    /// <summary>
    /// Pure, deterministic vertical taskbar bottom-anchor resolver (Left & Right vertical taskbars):
    /// 1) Tightens <paramref name="notifyTopPx"/> to include any XAML SystemTray.* buttons (like Show Hidden Icons &lt;/&gt;).
    /// 2) Steps up past any contiguous bottom-side shell widget while ignoring top-pinned Weather/Widgets and all app icons.
    /// </summary>
    public static int ComputeAdjustedAnchorBottomPx(
        int notifyTopPx,
        int taskbarTopPx,
        int taskbarHeightPx,
        double scale,
        IReadOnlyList<TaskbarShellButton> buttons)
    {
        if (buttons.Count == 0 || taskbarHeightPx <= 0)
            return notifyTopPx;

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

        if (widgets.Count == 0)
            return anchor;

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

        return anchor;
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

    private static bool IsUserAppOrNavButton(string automationId, string className)
    {
        if (className.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase))
            return true;
        if (automationId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase))
            return true;
        if (automationId is "StartButton" or "SearchButton" or "TaskViewButton")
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
        double widgetWidthDip,
        int horizontalOffsetPx,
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
        CachedObstacleAnchor? cached = Volatile.Read(ref _cachedAnchor);
        if (cached is not null &&
            cached.Edge == edge &&
            cached.TrayHwnd == trayHwnd &&
            cached.AnchorPx < anchorRightPx &&
            cached.AnchorPx > trayRect.Left + (int)(trayRect.Width * 0.25))
        {
            anchorRightPx = cached.AnchorPx;
        }

        int offsetScaled = (int)Math.Round(horizontalOffsetPx * scale);
        int widgetWidthPx = (int)Math.Round(widgetWidthDip * scale);
        int leftPx = anchorRightPx - offsetScaled - widgetWidthPx;

        int minLeftPx = trayRect.Left + (int)Math.Round(8 * scale);
        if (leftPx < minLeftPx) leftPx = minLeftPx;
        if (leftPx + widgetWidthPx > trayRect.Right) leftPx = trayRect.Right - widgetWidthPx;

        double taskbarHeightDip = trayRect.Height / scale;
        double widgetHeightDip = Math.Max(32, Math.Min(46, taskbarHeightDip - 6));
        double topDip = taskbarTopDip + (taskbarHeightDip - widgetHeightDip) / 2.0;

        return new TaskbarPlacement(
            ShouldBeVisible: true,
            Edge: edge,
            IsCompactVertical: false,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: notifyHwnd,
            LeftDip: leftPx / scale,
            TopDip: topDip,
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
        CachedObstacleAnchor? cached = Volatile.Read(ref _cachedAnchor);
        if (cached is not null &&
            cached.Edge == edge &&
            cached.TrayHwnd == trayHwnd &&
            cached.AnchorPx < anchorBottomPx &&
            cached.AnchorPx > trayRect.Top + (int)(trayRect.Height * 0.20))
        {
            anchorBottomPx = cached.AnchorPx;
        }

        double taskbarWidthDip = trayRect.Width / scale;
        bool isCompactVertical = taskbarWidthDip < CompactVerticalThresholdDip;

        double widgetWidthDip = Math.Max(40, taskbarWidthDip - 4);
        double widgetHeightDip = isCompactVertical ? 38 : 40;
        double leftDip = taskbarLeftDip + (taskbarWidthDip - widgetWidthDip) / 2.0;

        int gapScaled = (int)Math.Round(Math.Max(2, horizontalOffsetPx) * scale);
        int widgetHeightPx = (int)Math.Round(widgetHeightDip * scale);
        int topPx = anchorBottomPx - gapScaled - widgetHeightPx;

        int minTopPx = trayRect.Top + (int)Math.Round(8 * scale);
        if (topPx < minTopPx) topPx = minTopPx;
        if (topPx + widgetHeightPx > trayRect.Bottom) topPx = trayRect.Bottom - widgetHeightPx;

        return new TaskbarPlacement(
            ShouldBeVisible: true,
            Edge: edge,
            IsCompactVertical: isCompactVertical,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: notifyHwnd,
            LeftDip: leftDip,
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
        bool edgeChanged = edge != _lastProbedEdge || trayHwnd != _lastProbedTrayHwnd;
        bool geometryChanged = edgeChanged ||
                               trayRect.Left != _lastProbedTrayLeft ||
                               trayRect.Top != _lastProbedTrayTop ||
                               trayRect.Width != _lastProbedTrayWidth ||
                               trayRect.Height != _lastProbedTrayHeight ||
                               notifyPrimaryEdgePx != _lastProbedNotifyPrimaryEdge;

        // Immediately discard stale cache when taskbar moves to another monitor edge
        if (edgeChanged)
            Volatile.Write(ref _cachedAnchor, null);

        if (!geometryChanged && (nowMs - Volatile.Read(ref _lastProbeTickMs)) < ObstacleRefreshIntervalMs)
            return;

        if (Interlocked.CompareExchange(ref _probeRunning, 1, 0) != 0)
            return;

        _lastProbedEdge = edge;
        _lastProbedTrayHwnd = trayHwnd;
        _lastProbedTrayLeft = trayRect.Left;
        _lastProbedTrayTop = trayRect.Top;
        _lastProbedTrayWidth = trayRect.Width;
        _lastProbedTrayHeight = trayRect.Height;
        _lastProbedNotifyPrimaryEdge = notifyPrimaryEdgePx;
        Volatile.Write(ref _lastProbeTickMs, nowMs);

        // Per Microsoft UIA guidelines, always run cross-process UIA queries on an MTA background thread
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var buttons = QueryTaskbarShellButtons(trayHwnd);
                int newAnchor = edge is TaskbarEdge.Left or TaskbarEdge.Right
                    ? ComputeAdjustedAnchorBottomPx(notifyPrimaryEdgePx, trayRect.Top, trayRect.Height, scale, buttons)
                    : ComputeAdjustedAnchorRightPx(notifyPrimaryEdgePx, trayRect.Left, trayRect.Width, scale, buttons);

                CachedObstacleAnchor? next = newAnchor < notifyPrimaryEdgePx
                    ? new CachedObstacleAnchor(edge, trayHwnd, newAnchor)
                    : null;

                CachedObstacleAnchor? prev = Interlocked.Exchange(ref _cachedAnchor, next);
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
        var list = new List<TaskbarShellButton>(12);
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
            var cond = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton));

            AutomationElementCollection buttons = taskbar.FindAll(TreeScope.Descendants, cond);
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
            IsCompactVertical: edge is TaskbarEdge.Left or TaskbarEdge.Right,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: IntPtr.Zero,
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
            IsCompactVertical: false,
            TaskbarHwnd: IntPtr.Zero,
            TrayNotifyHwnd: IntPtr.Zero,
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
