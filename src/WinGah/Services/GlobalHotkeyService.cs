using System.Windows.Input;
using System.Windows.Interop;
using WinGah.Interop;

namespace WinGah.Services;

public sealed record HotkeyRegistrationResult(bool Success, string Message);

public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5747; // "WG"

    private readonly HwndSource _hwndSource;
    private bool _isRegistered;
    private uint _currentMods;
    private uint _currentVk;

    public event Action? HotkeyPressed;

    public uint CurrentModifiers => _currentMods;
    public uint CurrentVirtualKey => _currentVk;
    public bool IsRegistered => _isRegistered;

    public GlobalHotkeyService()
    {
        var p = new HwndSourceParameters("WinGahHotkeyHost")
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
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public static (bool IsSafe, string? Reason) ValidateShortcutSafety(uint modifiers, uint vk)
    {
        if (vk == 0)
            return (false, "لطفاً یک کلید اصلی انتخاب کنید.");

        // Disallow modifier keys themselves as the primary key
        Key key = KeyInterop.KeyFromVirtualKey((int)vk);
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
        {
            return (false, "کلید اصلی نمی‌تواند فقط کلید کنترلی باشد.");
        }

        // Disallow always-sensitive standalone system keys
        if (key is Key.PrintScreen or Key.Pause or Key.CapsLock or Key.NumLock
            or Key.Scroll or Key.Escape or Key.Tab or Key.Return or Key.Space
            or Key.Back or Key.Delete or Key.Insert)
        {
            return (false, "این کلید جزو کلیدهای حساس سیستم است و برای میانبر سراسری توصیه نمی‌شود.");
        }

        uint cleanMods = modifiers & (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT | NativeMethods.MOD_WIN);
        if (cleanMods == 0)
            return (false, "میانبر سراسری حتماً باید حداقل یک کلید ترکیبی (مثل Ctrl یا Alt) داشته باشد.");

        bool hasCtrl = (cleanMods & NativeMethods.MOD_CONTROL) != 0;
        bool hasAlt = (cleanMods & NativeMethods.MOD_ALT) != 0;
        bool hasShift = (cleanMods & NativeMethods.MOD_SHIFT) != 0;
        bool hasWin = (cleanMods & NativeMethods.MOD_WIN) != 0;
        int modCount = (hasCtrl ? 1 : 0) + (hasAlt ? 1 : 0) + (hasShift ? 1 : 0) + (hasWin ? 1 : 0);

        bool isFunctionKey = key is >= Key.F1 and <= Key.F12;

        // Shift-only breaks normal typing!
        if (hasShift && modCount == 1 && !isFunctionKey)
            return (false, "ترکیب Shift به تنهایی هنگام تایپ تداخل ایجاد می‌کند؛ از Ctrl+Alt یا مشابه استفاده کنید.");

        // Ctrl-only + common app keys
        if (hasCtrl && modCount == 1 && !isFunctionKey)
            return (false, "ترکیب Ctrl به تنهایی با میانبرهای رایج برنامه‌ها (مثل کپی/پیست/جستجو) تداخل دارد. مثلاً از Ctrl+Alt استفاده کنید.");

        // Alt-only + dangerous system keys
        if (hasAlt && modCount == 1 && (key is Key.F4 or Key.F6 or Key.Left or Key.Right or Key.Up or Key.Down))
            return (false, "این ترکیب با کلیدهای سیستمی ویندوز تداخل دارد.");

        // Win-only reserved Windows 11 shortcuts
        if (hasWin && modCount == 1)
        {
            if (key is Key.L or Key.D or Key.E or Key.R or Key.I or Key.S or Key.X or Key.V
                or Key.A or Key.N or Key.W or Key.P or Key.K or Key.G or Key.C or Key.M
                or Key.H or Key.Z or Key.U or Key.Q or Key.B or Key.T or Key.F)
            {
                return (false, "این ترکیب جزو میانبرهای رزروشده ویندوز ۱۱ است.");
            }
        }

        // Ctrl+Shift reserved combos
        if (hasCtrl && hasShift && modCount == 2 && key is Key.T or Key.N or Key.I or Key.J or Key.C or Key.V or Key.P)
            return (false, "این ترکیب در مرورگرها و ابزارهای برنامه‌نویسی بسیار پرکاربرد است؛ ترکیب دیگری انتخاب کنید.");

        return (true, null);
    }

    public HotkeyRegistrationResult TryApply(bool enabled, uint modifiers, uint vk)
    {
        if (!enabled)
        {
            UnregisterCurrent();
            return new HotkeyRegistrationResult(true, "میانبر سراسری غیرفعال شد.");
        }

        var (isSafe, reason) = ValidateShortcutSafety(modifiers, vk);
        if (!isSafe)
            return new HotkeyRegistrationResult(false, reason ?? "میانبر نامعتبر است.");

        uint prevMods = _currentMods;
        uint prevVk = _currentVk;
        bool wasRegistered = _isRegistered;

        UnregisterCurrent();

        uint cleanMods = modifiers & (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT | NativeMethods.MOD_WIN);
        bool ok = NativeMethods.RegisterHotKey(_hwndSource.Handle, HotkeyId, cleanMods | NativeMethods.MOD_NOREPEAT, vk);
        if (ok)
        {
            _isRegistered = true;
            _currentMods = cleanMods;
            _currentVk = vk;
            return new HotkeyRegistrationResult(true, $"میانبر {FormatShortcut(cleanMods, vk)} با موفقیت ثبت شد.");
        }

        // Roll back previous valid hotkey if there was one
        if (wasRegistered && prevVk != 0)
        {
            if (NativeMethods.RegisterHotKey(_hwndSource.Handle, HotkeyId, prevMods | NativeMethods.MOD_NOREPEAT, prevVk))
            {
                _isRegistered = true;
                _currentMods = prevMods;
                _currentVk = prevVk;
            }
        }

        return new HotkeyRegistrationResult(false, "این میانبر قبلاً توسط ویندوز یا برنامه دیگری اشغال شده است. ترکیب دیگری امتحان کنید.");
    }

    /// <summary>
    /// On startup, tries the saved hotkey; if taken by another app, tries safe non-conflicting fallbacks.
    /// </summary>
    public (bool Registered, uint Mods, uint Vk) RegisterWithSafeFallback(bool enabled, uint preferredMods, uint preferredVk)
    {
        if (!enabled)
        {
            UnregisterCurrent();
            return (false, preferredMods, preferredVk);
        }

        if (TryApply(true, preferredMods, preferredVk).Success)
            return (true, _currentMods, _currentVk);

        (uint Mods, uint Vk)[] fallbacks =
        [
            (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x47), // Ctrl+Alt+G
            (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x57), // Ctrl+Alt+W
            (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x51), // Ctrl+Alt+Q
            (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT, 0x47),
            (NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT, 0x47)
        ];

        foreach (var (m, v) in fallbacks)
        {
            if (TryApply(true, m, v).Success)
                return (true, _currentMods, _currentVk);
        }

        return (false, preferredMods, preferredVk);
    }

    public void UnregisterCurrent()
    {
        if (_isRegistered)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, HotkeyId);
            _isRegistered = false;
        }
    }

    public static string FormatShortcut(uint modifiers, uint vk)
    {
        if (vk == 0) return "تنظیم نشده";
        var parts = new List<string>(4);
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");

        Key key = KeyInterop.KeyFromVirtualKey((int)vk);
        string keyText = key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            Key.OemTilde => "`",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            _ => key.ToString()
        };
        parts.Add(keyText);
        return string.Join(" + ", parts);
    }

    public static uint ToWin32Modifiers(ModifierKeys mods)
    {
        uint res = 0;
        if (mods.HasFlag(ModifierKeys.Control)) res |= NativeMethods.MOD_CONTROL;
        if (mods.HasFlag(ModifierKeys.Alt)) res |= NativeMethods.MOD_ALT;
        if (mods.HasFlag(ModifierKeys.Shift)) res |= NativeMethods.MOD_SHIFT;
        if (mods.HasFlag(ModifierKeys.Windows)) res |= NativeMethods.MOD_WIN;
        return res;
    }

    public void Dispose()
    {
        UnregisterCurrent();
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
