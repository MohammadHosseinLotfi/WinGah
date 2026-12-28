using System.Windows;
using System.Windows.Media;
using WinGah.Models;

namespace WinGah.Services;

public sealed class ThemeService
{
    public ThemePalette ActivePalette { get; private set; } = CreateWindowsGlassDark();

    public ThemePalette ResolvePalette(AppSettings settings, int currentShamsiMonth)
    {
        bool isDark = settings.BaseAppearance switch
        {
            BaseAppearance.Dark => true,
            BaseAppearance.Light => false,
            _ => !SettingsService.IsWindowsAppsLightTheme()
        };

        SeasonKind effectiveSeason = settings.ThemeMode switch
        {
            WinGahThemeMode.AutoSeason => PersianCalendarEngine.GetSeasonForShamsiMonth(currentShamsiMonth),
            WinGahThemeMode.Spring => SeasonKind.Spring,
            WinGahThemeMode.Summer => SeasonKind.Summer,
            WinGahThemeMode.Autumn => SeasonKind.Autumn,
            WinGahThemeMode.Winter => SeasonKind.Winter,
            _ => SeasonKind.None
        };

        return effectiveSeason switch
        {
            SeasonKind.Spring => isDark ? CreateSpringDark() : CreateSpringLight(),
            SeasonKind.Summer => isDark ? CreateSummerDark() : CreateSummerLight(),
            SeasonKind.Autumn => isDark ? CreateAutumnDark() : CreateAutumnLight(),
            SeasonKind.Winter => isDark ? CreateWinterDark() : CreateWinterLight(),
            _ => isDark ? CreateWindowsGlassDark() : CreateWindowsGlassLight()
        };
    }

    public void ApplyTheme(AppSettings settings, int currentShamsiMonth)
    {
        ThemePalette p = ResolvePalette(settings, currentShamsiMonth);
        ActivePalette = p;

        ResourceDictionary res = Application.Current.Resources;

        res["WindowBgBrush"] = MakeLinearGradient(p.WindowBgTop, p.WindowBgBottom, 0.15, 0, 0.85, 1);
        res["SideCardBgBrush"] = MakeLinearGradient(p.SideCardBgTop, p.SideCardBgBottom, 0.1, 0, 0.9, 1);
        res["SurfaceBgBrush"] = MakeSolid(p.SurfaceBg);
        res["SurfaceHoverBrush"] = MakeSolid(p.SurfaceHoverBg);
        res["InputBgBrush"] = MakeSolid(p.InputBg);

        res["CardBorderBrush"] = MakeSolid(p.BorderBrush);
        res["SubtleBorderBrush"] = MakeSolid(p.SubtleBorderBrush);
        res["InnerHighlightBrush"] = MakeSolid(p.InnerHighlight);

        res["TextPrimaryBrush"] = MakeSolid(p.TextPrimary);
        res["TextSecondaryBrush"] = MakeSolid(p.TextSecondary);
        res["TextMutedBrush"] = MakeSolid(p.TextMuted);

        res["AccentBrush"] = MakeSolid(p.Accent);
        res["AccentHoverBrush"] = MakeSolid(p.AccentHover);
        res["AccentSoftBrush"] = MakeSolid(p.AccentSoft);
        res["AccentOnFillBrush"] = MakeSolid(p.AccentOnFill);

        res["HolidayTextBrush"] = MakeSolid(p.HolidayText);
        res["HolidaySoftBrush"] = MakeSolid(p.HolidaySoft);

        res["GlowColor1"] = ParseColor(p.GlowColor1);
        res["GlowColor2"] = ParseColor(p.GlowColor2);

        res["BadgeIranBgBrush"] = MakeSolid(p.BadgeIranBg);
        res["BadgeIranFgBrush"] = MakeSolid(p.BadgeIranFg);
        res["BadgeAncientBgBrush"] = MakeSolid(p.BadgeAncientBg);
        res["BadgeAncientFgBrush"] = MakeSolid(p.BadgeAncientFg);
        res["BadgeIntlBgBrush"] = MakeSolid(p.BadgeIntlBg);
        res["BadgeIntlFgBrush"] = MakeSolid(p.BadgeIntlFg);

        res["DndAccentBrush"] = MakeSolid(p.IsDark ? "#C4B5FD" : "#6D28D9");
        res["DndSoftBrush"] = MakeSolid(p.IsDark ? "#22A78BFA" : "#1A7C3AED");
        res["DndBorderBrush"] = MakeSolid(p.IsDark ? "#66A78BFA" : "#557C3AED");
    }

    private static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush MakeSolid(string hex)
    {
        var brush = new SolidColorBrush(ParseColor(hex));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush MakeLinearGradient(string topHex, string bottomHex, double x1, double y1, double x2, double y2)
    {
        var brush = new LinearGradientBrush(ParseColor(topHex), ParseColor(bottomHex), new Point(x1, y1), new Point(x2, y2));
        brush.Freeze();
        return brush;
    }

    // --- Curated Palettes ---

    private static ThemePalette CreateWindowsGlassDark() => new()
    {
        DisplayName = "شیشه‌ای ویندوز ۱۱",
        ActiveSeason = SeasonKind.None,
        IsDark = true,
        WindowBgTop = "#F5151D29",
        WindowBgBottom = "#FA0E141F",
        SideCardBgTop = "#F417202E",
        SideCardBgBottom = "#F9101723",
        SurfaceBg = "#14FFFFFF",
        SurfaceHoverBg = "#22FFFFFF",
        InputBg = "#1EFFFFFF",
        BorderBrush = "#30FFFFFF",
        SubtleBorderBrush = "#18FFFFFF",
        InnerHighlight = "#24FFFFFF",
        TextPrimary = "#F8FAFC",
        TextSecondary = "#CBD5E1",
        TextMuted = "#7C8DA3",
        Accent = "#2DD4BF",
        AccentHover = "#5EEAD4",
        AccentSoft = "#292DD4BF",
        AccentOnFill = "#062321",
        HolidayText = "#FB7185",
        HolidaySoft = "#28FB7185",
        GlowColor1 = "#262DD4BF",
        GlowColor2 = "#1A38BDF8",
        BadgeIranBg = "#282DD4BF",
        BadgeIranFg = "#5EEAD4",
        BadgeAncientBg = "#28F59E0B",
        BadgeAncientFg = "#FCD34D",
        BadgeIntlBg = "#2660A5FA",
        BadgeIntlFg = "#93C5FD"
    };

    private static ThemePalette CreateWindowsGlassLight() => new()
    {
        DisplayName = "شیشه‌ای روشن",
        ActiveSeason = SeasonKind.None,
        IsDark = false,
        WindowBgTop = "#F6F8FBFC",
        WindowBgBottom = "#FBECF3F7",
        SideCardBgTop = "#F5F6FAFC",
        SideCardBgBottom = "#FAEBF2F6",
        SurfaceBg = "#A8FFFFFF",
        SurfaceHoverBg = "#E0FFFFFF",
        InputBg = "#D8FFFFFF",
        BorderBrush = "#240F172A",
        SubtleBorderBrush = "#140F172A",
        InnerHighlight = "#90FFFFFF",
        TextPrimary = "#0F172A",
        TextSecondary = "#334155",
        TextMuted = "#64748B",
        Accent = "#0D9488",
        AccentHover = "#0F766E",
        AccentSoft = "#220D9488",
        AccentOnFill = "#FFFFFF",
        HolidayText = "#DC2626",
        HolidaySoft = "#1FDC2626",
        GlowColor1 = "#2214B8A6",
        GlowColor2 = "#1A38BDF8",
        BadgeIranBg = "#1F0D9488",
        BadgeIranFg = "#0F766E",
        BadgeAncientBg = "#24D97706",
        BadgeAncientFg = "#B45309",
        BadgeIntlBg = "#202563EB",
        BadgeIntlFg = "#1D4ED8"
    };

    private static ThemePalette CreateWinterDark() => new()
    {
        DisplayName = "زمستان برفی",
        ActiveSeason = SeasonKind.Winter,
        IsDark = true,
        WindowBgTop = "#F50D1B2D",
        WindowBgBottom = "#FA11223A",
        SideCardBgTop = "#F4102035",
        SideCardBgBottom = "#F9132640",
        SurfaceBg = "#15E0F2FE",
        SurfaceHoverBg = "#24BAE6FD",
        InputBg = "#1CE0F2FE",
        BorderBrush = "#367DD3FC",
        SubtleBorderBrush = "#1C7DD3FC",
        InnerHighlight = "#2CE0F2FE",
        TextPrimary = "#F0F9FF",
        TextSecondary = "#BAE6FD",
        TextMuted = "#7DA2BF",
        Accent = "#38BDF8",
        AccentHover = "#7DD3FC",
        AccentSoft = "#2B38BDF8",
        AccentOnFill = "#072030",
        HolidayText = "#FB7185",
        HolidaySoft = "#28FB7185",
        GlowColor1 = "#2E38BDF8",
        GlowColor2 = "#1E818CF8",
        BadgeIranBg = "#2A38BDF8",
        BadgeIranFg = "#7DD3FC",
        BadgeAncientBg = "#2AFBBF24",
        BadgeAncientFg = "#FDE68A",
        BadgeIntlBg = "#28A78BFA",
        BadgeIntlFg = "#DDD6FE"
    };

    private static ThemePalette CreateWinterLight() => new()
    {
        DisplayName = "زمستان برفی",
        ActiveSeason = SeasonKind.Winter,
        IsDark = false,
        WindowBgTop = "#F6F1F8FF",
        WindowBgBottom = "#FBE4EFFA",
        SideCardBgTop = "#F5EFF6FE",
        SideCardBgBottom = "#FAE2EDF9",
        SurfaceBg = "#B5FFFFFF",
        SurfaceHoverBg = "#E6FFFFFF",
        InputBg = "#DCFFFFFF",
        BorderBrush = "#2E0284C7",
        SubtleBorderBrush = "#180284C7",
        InnerHighlight = "#98FFFFFF",
        TextPrimary = "#0C1E33",
        TextSecondary = "#2F4A66",
        TextMuted = "#607D9B",
        Accent = "#0284C7",
        AccentHover = "#0369A1",
        AccentSoft = "#220284C7",
        AccentOnFill = "#FFFFFF",
        HolidayText = "#E11D48",
        HolidaySoft = "#1EE11D48",
        GlowColor1 = "#2638BDF8",
        GlowColor2 = "#1C93C5FD",
        BadgeIranBg = "#200284C7",
        BadgeIranFg = "#0369A1",
        BadgeAncientBg = "#24D97706",
        BadgeAncientFg = "#B45309",
        BadgeIntlBg = "#206366F1",
        BadgeIntlFg = "#4338CA"
    };

    private static ThemePalette CreateSpringDark() => new()
    {
        DisplayName = "بهار شکوفه‌ای",
        ActiveSeason = SeasonKind.Spring,
        IsDark = true,
        WindowBgTop = "#F511211E",
        WindowBgBottom = "#FA1B1A26",
        SideCardBgTop = "#F4142422",
        SideCardBgBottom = "#F91E1C29",
        SurfaceBg = "#14FFFFFF",
        SurfaceHoverBg = "#22FFFFFF",
        InputBg = "#1CFFFFFF",
        BorderBrush = "#34F9A8D4",
        SubtleBorderBrush = "#1CFFFFFF",
        InnerHighlight = "#24FBCFE8",
        TextPrimary = "#F8FAFC",
        TextSecondary = "#D5E6DF",
        TextMuted = "#88A199",
        Accent = "#34D399",
        AccentHover = "#6EE7B7",
        AccentSoft = "#2A34D399",
        AccentOnFill = "#06271C",
        HolidayText = "#FB7185",
        HolidaySoft = "#28FB7185",
        GlowColor1 = "#2AF472B6",
        GlowColor2 = "#2434D399",
        BadgeIranBg = "#2A34D399",
        BadgeIranFg = "#6EE7B7",
        BadgeAncientBg = "#2BF472B6",
        BadgeAncientFg = "#FBCFE8",
        BadgeIntlBg = "#2660A5FA",
        BadgeIntlFg = "#93C5FD"
    };

    private static ThemePalette CreateSpringLight() => new()
    {
        DisplayName = "بهار شکوفه‌ای",
        ActiveSeason = SeasonKind.Spring,
        IsDark = false,
        WindowBgTop = "#F6F3FBF7",
        WindowBgBottom = "#FBFDF1F6",
        SideCardBgTop = "#F5F2FAF6",
        SideCardBgBottom = "#FAFCEEF4",
        SurfaceBg = "#B5FFFFFF",
        SurfaceHoverBg = "#E8FFFFFF",
        InputBg = "#DCFFFFFF",
        BorderBrush = "#2C059669",
        SubtleBorderBrush = "#18059669",
        InnerHighlight = "#95FFFFFF",
        TextPrimary = "#0F241D",
        TextSecondary = "#335247",
        TextMuted = "#648276",
        Accent = "#059669",
        AccentHover = "#047857",
        AccentSoft = "#22059669",
        AccentOnFill = "#FFFFFF",
        HolidayText = "#E11D48",
        HolidaySoft = "#1EE11D48",
        GlowColor1 = "#2CF472B6",
        GlowColor2 = "#2234D399",
        BadgeIranBg = "#20059669",
        BadgeIranFg = "#047857",
        BadgeAncientBg = "#24DB2777",
        BadgeAncientFg = "#BE185D",
        BadgeIntlBg = "#202563EB",
        BadgeIntlFg = "#1D4ED8"
    };

    private static ThemePalette CreateSummerDark() => new()
    {
        DisplayName = "تابستان آفتابی",
        ActiveSeason = SeasonKind.Summer,
        IsDark = true,
        WindowBgTop = "#F50E2029",
        WindowBgBottom = "#FA1B212A",
        SideCardBgTop = "#F411242E",
        SideCardBgBottom = "#F91E242E",
        SurfaceBg = "#15FFFFFF",
        SurfaceHoverBg = "#24FFFFFF",
        InputBg = "#1DFFFFFF",
        BorderBrush = "#34FBBF24",
        SubtleBorderBrush = "#1CFFFFFF",
        InnerHighlight = "#26FDE68A",
        TextPrimary = "#F8FAFC",
        TextSecondary = "#CBDCE4",
        TextMuted = "#7F99A8",
        Accent = "#22D3EE",
        AccentHover = "#67E8F9",
        AccentSoft = "#2A22D3EE",
        AccentOnFill = "#06252B",
        HolidayText = "#FB7185",
        HolidaySoft = "#28FB7185",
        GlowColor1 = "#2CFBBF24",
        GlowColor2 = "#2222D3EE",
        BadgeIranBg = "#2A22D3EE",
        BadgeIranFg = "#67E8F9",
        BadgeAncientBg = "#2DF59E0B",
        BadgeAncientFg = "#FDE68A",
        BadgeIntlBg = "#2660A5FA",
        BadgeIntlFg = "#93C5FD"
    };

    private static ThemePalette CreateSummerLight() => new()
    {
        DisplayName = "تابستان آفتابی",
        ActiveSeason = SeasonKind.Summer,
        IsDark = false,
        WindowBgTop = "#F6F2FBFC",
        WindowBgBottom = "#FBFEF7E8",
        SideCardBgTop = "#F5F0FAFB",
        SideCardBgBottom = "#FAFDF5E4",
        SurfaceBg = "#B8FFFFFF",
        SurfaceHoverBg = "#EAFFFFFF",
        InputBg = "#DCFFFFFF",
        BorderBrush = "#2C0891B2",
        SubtleBorderBrush = "#180891B2",
        InnerHighlight = "#98FFFFFF",
        TextPrimary = "#0D242C",
        TextSecondary = "#315360",
        TextMuted = "#5E7F8C",
        Accent = "#0891B2",
        AccentHover = "#0E7490",
        AccentSoft = "#220891B2",
        AccentOnFill = "#FFFFFF",
        HolidayText = "#DC2626",
        HolidaySoft = "#1FDC2626",
        GlowColor1 = "#2EF59E0B",
        GlowColor2 = "#2206B6D4",
        BadgeIranBg = "#200891B2",
        BadgeIranFg = "#0E7490",
        BadgeAncientBg = "#28D97706",
        BadgeAncientFg = "#B45309",
        BadgeIntlBg = "#202563EB",
        BadgeIntlFg = "#1D4ED8"
    };

    private static ThemePalette CreateAutumnDark() => new()
    {
        DisplayName = "پاییز طلایی",
        ActiveSeason = SeasonKind.Autumn,
        IsDark = true,
        WindowBgTop = "#F5211714",
        WindowBgBottom = "#FA291A16",
        SideCardBgTop = "#F4241916",
        SideCardBgBottom = "#F92C1D18",
        SurfaceBg = "#16FFF7ED",
        SurfaceHoverBg = "#24FED7AA",
        InputBg = "#1CFFF7ED",
        BorderBrush = "#38F59E0B",
        SubtleBorderBrush = "#1EF59E0B",
        InnerHighlight = "#26FDE68A",
        TextPrimary = "#FFFBEB",
        TextSecondary = "#E7D5C5",
        TextMuted = "#A89080",
        Accent = "#F59E0B",
        AccentHover = "#FBBF24",
        AccentSoft = "#2CF59E0B",
        AccentOnFill = "#291403",
        HolidayText = "#FB7185",
        HolidaySoft = "#2AFB7185",
        GlowColor1 = "#2EF97316",
        GlowColor2 = "#20E11D48",
        BadgeIranBg = "#2CF59E0B",
        BadgeIranFg = "#FCD34D",
        BadgeAncientBg = "#2CF97316",
        BadgeAncientFg = "#FDBA74",
        BadgeIntlBg = "#2660A5FA",
        BadgeIntlFg = "#93C5FD"
    };

    private static ThemePalette CreateAutumnLight() => new()
    {
        DisplayName = "پاییز طلایی",
        ActiveSeason = SeasonKind.Autumn,
        IsDark = false,
        WindowBgTop = "#F6FDF8F2",
        WindowBgBottom = "#FBF8EAE0",
        SideCardBgTop = "#F5FCF6F0",
        SideCardBgBottom = "#FAF6E7DC",
        SurfaceBg = "#B8FFFFFF",
        SurfaceHoverBg = "#EBFFFFFF",
        InputBg = "#DEFFFFFF",
        BorderBrush = "#30D97706",
        SubtleBorderBrush = "#1AD97706",
        InnerHighlight = "#98FFFFFF",
        TextPrimary = "#2A1810",
        TextSecondary = "#5C3D2E",
        TextMuted = "#8A695A",
        Accent = "#D97706",
        AccentHover = "#B45309",
        AccentSoft = "#22D97706",
        AccentOnFill = "#FFFFFF",
        HolidayText = "#DC2626",
        HolidaySoft = "#1FDC2626",
        GlowColor1 = "#28F97316",
        GlowColor2 = "#20E11D48",
        BadgeIranBg = "#22D97706",
        BadgeIranFg = "#B45309",
        BadgeAncientBg = "#24EA580C",
        BadgeAncientFg = "#C2410C",
        BadgeIntlBg = "#202563EB",
        BadgeIntlFg = "#1D4ED8"
    };
}
