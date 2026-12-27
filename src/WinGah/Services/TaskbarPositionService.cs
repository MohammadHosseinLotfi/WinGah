using System.Runtime.InteropServices;
using System.Windows;
using WinGah.Interop;

namespace WinGah.Services;

public readonly record struct TaskbarPlacement(
    bool ShouldBeVisible,
    IntPtr TaskbarHwnd,
    IntPtr TrayNotifyHwnd,
    double LeftDip,
    double TopDip,
    double HeightDip,
    double TaskbarTopDip,
    double MonitorRightDip,
    double DpiScale);

public sealed class TaskbarPositionService
{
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

        double monitorRightDip = (hasMon ? monInfo.rcMonitor.Right : trayRect.Right) / scale;
        double taskbarTopDip = trayRect.Top / scale;

        // If taskbar is auto-hidden off-screen, hide widget cleanly
        if (hasMon && trayRect.Top >= monInfo.rcMonitor.Bottom - 4)
        {
            return new TaskbarPlacement(false, trayHwnd, IntPtr.Zero, 0, 0, 0, taskbarTopDip, monitorRightDip, scale);
        }

        // Hide ONLY when a real fullscreen game/video/presentation is active on the primary monitor
        if (IsRealFullscreenActive(hasMon ? monInfo.rcMonitor : default, hasMon, trayHwnd, ownWindowHandle, flyoutWindowHandle))
        {
            return new TaskbarPlacement(false, trayHwnd, IntPtr.Zero, 0, 0, 0, taskbarTopDip, monitorRightDip, scale);
        }

        // Locate TrayNotifyWnd (contains system tray icons + Windows clock on the right side)
        IntPtr notifyHwnd = NativeMethods.FindWindowExW(trayHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        int anchorRightPx;
        if (notifyHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(notifyHwnd, out var notifyRect) && notifyRect.Width > 20)
        {
            anchorRightPx = notifyRect.Left;
        }
        else
        {
            anchorRightPx = trayRect.Right - (int)Math.Round(180 * scale);
        }

        int offsetScaled = (int)Math.Round(horizontalOffsetPx * scale);
        int widgetWidthPx = (int)Math.Round(widgetWidthDip * scale);
        int leftPx = anchorRightPx - offsetScaled - widgetWidthPx;

        int minLeftPx = trayRect.Left + (int)Math.Round(8 * scale);
        if (leftPx < minLeftPx) leftPx = minLeftPx;
        if (leftPx + widgetWidthPx > trayRect.Right) leftPx = trayRect.Right - widgetWidthPx;

        double taskbarHeightDip = trayRect.Height / scale;
        double widgetHeightDip = Math.Max(32, taskbarHeightDip - 6);
        double topDip = taskbarTopDip + (taskbarHeightDip - widgetHeightDip) / 2.0;

        return new TaskbarPlacement(
            ShouldBeVisible: true,
            TaskbarHwnd: trayHwnd,
            TrayNotifyHwnd: notifyHwnd,
            LeftDip: leftPx / scale,
            TopDip: topDip,
            HeightDip: widgetHeightDip,
            TaskbarTopDip: taskbarTopDip,
            MonitorRightDip: monitorRightDip,
            DpiScale: scale);
    }

    private static TaskbarPlacement ComputeFallbackPlacement(double widgetWidthDip, int horizontalOffsetPx)
    {
        Rect work = SystemParameters.WorkArea;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double screenW = SystemParameters.PrimaryScreenWidth;
        double taskbarH = Math.Max(40, screenH - work.Bottom);
        double widgetH = Math.Max(32, taskbarH - 6);
        double top = work.Bottom + (taskbarH - widgetH) / 2.0;
        double left = Math.Max(8, screenW - 180 - horizontalOffsetPx - widgetWidthDip);
        return new TaskbarPlacement(true, IntPtr.Zero, IntPtr.Zero, left, top, widgetH, work.Bottom, screenW, 1.0);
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
