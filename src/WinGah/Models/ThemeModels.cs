namespace WinGah.Models;

public enum WinGahThemeMode
{
    AutoSeason = 0,
    WindowsGlass = 1,
    Spring = 2,
    Summer = 3,
    Autumn = 4,
    Winter = 5
}

public enum BaseAppearance
{
    System = 0,
    Dark = 1,
    Light = 2
}

public enum SeasonKind
{
    None = 0,
    Spring = 1,
    Summer = 2,
    Autumn = 3,
    Winter = 4
}

public sealed class ThemePalette
{
    public required string DisplayName { get; init; }
    public required SeasonKind ActiveSeason { get; init; }
    public required bool IsDark { get; init; }

    public required string WindowBgTop { get; init; }
    public required string WindowBgBottom { get; init; }
    public required string SideCardBgTop { get; init; }
    public required string SideCardBgBottom { get; init; }
    public required string SurfaceBg { get; init; }
    public required string SurfaceHoverBg { get; init; }
    public required string InputBg { get; init; }

    public required string BorderBrush { get; init; }
    public required string SubtleBorderBrush { get; init; }
    public required string InnerHighlight { get; init; }

    public required string TextPrimary { get; init; }
    public required string TextSecondary { get; init; }
    public required string TextMuted { get; init; }

    public required string Accent { get; init; }
    public required string AccentHover { get; init; }
    public required string AccentSoft { get; init; }
    public required string AccentOnFill { get; init; }

    public required string HolidayText { get; init; }
    public required string HolidaySoft { get; init; }

    public required string GlowColor1 { get; init; }
    public required string GlowColor2 { get; init; }

    public required string BadgeIranBg { get; init; }
    public required string BadgeIranFg { get; init; }
    public required string BadgeAncientBg { get; init; }
    public required string BadgeAncientFg { get; init; }
    public required string BadgeIntlBg { get; init; }
    public required string BadgeIntlFg { get; init; }
}
