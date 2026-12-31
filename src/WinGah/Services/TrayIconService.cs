using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinGah.Interop;

namespace WinGah.Services;

public sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;
    private static readonly FontFamily EmbeddedEstedadFont =
        new(new Uri("pack://application:,,,/WinGah;component/Assets/Fonts/"), "./#Estedad");
    private static readonly Typeface DayTypeface =
        new(EmbeddedEstedadFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Pen IconBorderPen = CreateFrozenPen(Color.FromArgb(140, 255, 255, 255), 1.2);
    private static readonly SolidColorBrush TopStripBrush = CreateFrozenBrush(Color.FromArgb(75, 255, 255, 255));

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var p = new Pen(CreateFrozenBrush(color), thickness);
        p.Freeze();
        return p;
    }

    private readonly HwndSource _hwndSource;
    private readonly uint _taskbarCreatedMsg;
    private IntPtr _currentIcon = IntPtr.Zero;
    private bool _added;
    private int _lastDay = -1;
    private bool _lastUsePersianDigits = true;
    private string _lastAccent = "";
    private string _lastTip = "";

    public event Action? LeftClicked;
    public event Action<int, int>? RightClicked;
    public event Action? TaskbarRecreated;
    public event Action? SystemSettingsChanged;

    public TrayIconService()
    {
        _taskbarCreatedMsg = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

        var p = new HwndSourceParameters("WinGahTrayHost")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(p);
        _hwndSource.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_TRAYICON)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == NativeMethods.WM_LBUTTONUP || mouseMsg == NativeMethods.WM_LBUTTONDBLCLK)
            {
                handled = true;
                LeftClicked?.Invoke();
            }
            else if (mouseMsg == NativeMethods.WM_RBUTTONUP)
            {
                handled = true;
                NativeMethods.GetCursorPos(out var pt);
                RightClicked?.Invoke(pt.X, pt.Y);
            }
        }
        else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            _added = false;
            ReAddIcon();
            TaskbarRecreated?.Invoke();
        }
        else if (msg == NativeMethods.WM_SETTINGCHANGE || msg == NativeMethods.WM_DISPLAYCHANGE)
        {
            SystemSettingsChanged?.Invoke();
        }

        return IntPtr.Zero;
    }

    public void Update(int shamsiDay, string accentHex, string tooltip)
    {
        bool usePersian = PersianCalendarEngine.UsePersianDigits;
        bool iconChanged = shamsiDay != _lastDay ||
                           usePersian != _lastUsePersianDigits ||
                           !string.Equals(accentHex, _lastAccent, StringComparison.OrdinalIgnoreCase);
        bool tipChanged = !string.Equals(tooltip, _lastTip, StringComparison.Ordinal);

        if (!iconChanged && !tipChanged && _added) return;

        if (iconChanged || _currentIcon == IntPtr.Zero)
        {
            IntPtr newIcon = CreateDayNumberIcon(shamsiDay, accentHex);
            if (newIcon != IntPtr.Zero)
            {
                IntPtr old = _currentIcon;
                _currentIcon = newIcon;
                if (old != IntPtr.Zero)
                    NativeMethods.DestroyIcon(old);
            }
            _lastDay = shamsiDay;
            _lastUsePersianDigits = usePersian;
            _lastAccent = accentHex;
        }

        _lastTip = tooltip.Length > 120 ? tooltip[..120] : tooltip;

        var data = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_TRAYICON,
            hIcon = _currentIcon,
            szTip = _lastTip
        };

        if (!_added)
        {
            _added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
        }
        else
        {
            if (!NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_MODIFY, ref data))
                _added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
        }
    }

    private void ReAddIcon()
    {
        if (_currentIcon == IntPtr.Zero) return;
        var data = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_TRAYICON,
            hIcon = _currentIcon,
            szTip = _lastTip
        };
        _added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
    }

    private static IntPtr CreateDayNumberIcon(int day, string accentHex)
    {
        const int size = 32;
        Color accentColor;
        try
        {
            accentColor = (Color)ColorConverter.ConvertFromString(accentHex);
        }
        catch
        {
            accentColor = Color.FromRgb(20, 184, 166);
        }

        Color darkerAccent = Color.FromRgb(
            (byte)(accentColor.R * 0.65),
            (byte)(accentColor.G * 0.65),
            (byte)(accentColor.B * 0.65));

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            // Rounded calendar badge background
            var bgBrush = new LinearGradientBrush(accentColor, darkerAccent, new Point(0, 0), new Point(1, 1));
            bgBrush.Freeze();
            dc.DrawRoundedRectangle(bgBrush, IconBorderPen, new Rect(1.5, 1.5, size - 3, size - 3), 7, 7);

            // Top calendar binding strip
            dc.DrawRoundedRectangle(
                TopStripBrush,
                null,
                new Rect(6, 4.2, size - 12, 3.0),
                1.5, 1.5);

            // Persian day numeral
            string dayText = PersianCalendarEngine.ToPersianDigits(day);
            double fontSize = day >= 10 ? 17.5 : 19.5;

            var formatted = new FormattedText(
                dayText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                DayTypeface,
                fontSize,
                Brushes.White,
                1.0);

            double tx = (size - formatted.Width) / 2.0;
            double ty = 8.2 + (size - 10 - formatted.Height) / 2.0;
            dc.DrawText(formatted, new Point(tx, ty));
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        int stride = size * 4;
        byte[] pixels = new byte[stride * size];
        rtb.CopyPixels(pixels, stride, 0);

        return CreateIconFromBgra32(pixels, size, size);
    }

    private static IntPtr CreateIconFromBgra32(byte[] bgraPixels, int width, int height)
    {
        var bmi = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down DIB
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };

        IntPtr hColor = NativeMethods.CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr pBits, IntPtr.Zero, 0);
        if (hColor == IntPtr.Zero) return IntPtr.Zero;

        Marshal.Copy(bgraPixels, 0, pBits, bgraPixels.Length);

        IntPtr hMask = NativeMethods.CreateBitmap(width, height, 1, 1, IntPtr.Zero);
        if (hMask == IntPtr.Zero)
        {
            NativeMethods.DeleteObject(hColor);
            return IntPtr.Zero;
        }

        var iconInfo = new NativeMethods.ICONINFO
        {
            fIcon = true,
            xHotspot = 0,
            yHotspot = 0,
            hbmMask = hMask,
            hbmColor = hColor
        };

        IntPtr hIcon = NativeMethods.CreateIconIndirect(ref iconInfo);
        NativeMethods.DeleteObject(hColor);
        NativeMethods.DeleteObject(hMask);
        return hIcon;
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = new NativeMethods.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
                hWnd = _hwndSource.Handle,
                uID = TrayIconId
            };
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
            _added = false;
        }

        if (_currentIcon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_currentIcon);
            _currentIcon = IntPtr.Zero;
        }

        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
