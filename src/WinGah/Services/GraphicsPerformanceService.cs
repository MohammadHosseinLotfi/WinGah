using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace WinGah.Services;

public enum GraphicsPerformanceProfile
{
    /// <summary>
    /// WPF Rendering Tier 0 (software rendering / old GPU / VM / RDP) or Windows UI animations disabled.
    /// Disables pixel-shader DropShadowEffects, seasonal particle loop, and heavy slide animations.
    /// </summary>
    SoftwareLowEnd = 0,

    /// <summary>
    /// WPF Rendering Tier 1 (partial hardware acceleration, e.g., older integrated GPUs).
    /// Keeps Performance-biased frozen shadows and throttles seasonal particles to ~30 FPS with reduced count.
    /// </summary>
    Balanced = 1,

    /// <summary>
    /// WPF Rendering Tier 2 (full hardware acceleration) with Windows UI animations enabled.
    /// Full visual richness with zero-allocation frozen brushes and Performance-biased frozen shadows.
    /// </summary>
    Full = 2
}

/// <summary>
/// Automatically adapts WinGah's rendering cost to the host system's graphics tier and Windows animation settings.
/// Based on official Microsoft Learn WPF guidance:
/// - RenderCapability.Tier (high-order word: 0 = software, 1 = partial HW, 2 = full HW)
/// - SystemParameters.ClientAreaAnimation (respects Windows Performance Options)
/// - Freezable.Freeze() &amp; DropShadowEffect.RenderingBias = Performance
/// </summary>
public static class GraphicsPerformanceService
{
    public static int CurrentRenderTier => RenderCapability.Tier >> 16;

    public static GraphicsPerformanceProfile CurrentProfile =>
        ResolveProfile(CurrentRenderTier, SystemParameters.ClientAreaAnimation);

    public static bool ShouldAnimateWindows =>
        CurrentProfile != GraphicsPerformanceProfile.SoftwareLowEnd;

    public static bool ShouldRenderParticles(bool userEnabled) =>
        userEnabled && CurrentProfile != GraphicsPerformanceProfile.SoftwareLowEnd;

    public static GraphicsPerformanceProfile ResolveProfile(int renderTier, bool clientAreaAnimationEnabled)
    {
        if (renderTier <= 0 || !clientAreaAnimationEnabled)
            return GraphicsPerformanceProfile.SoftwareLowEnd;

        return renderTier == 1
            ? GraphicsPerformanceProfile.Balanced
            : GraphicsPerformanceProfile.Full;
    }

    public static double GetParticleFrameIntervalSeconds(GraphicsPerformanceProfile profile) => profile switch
    {
        GraphicsPerformanceProfile.Full => 0.015,     // ~60 FPS
        GraphicsPerformanceProfile.Balanced => 0.032, // ~30 FPS
        _ => 0.066                                    // Disabled in SoftwareLowEnd
    };

    public static double GetParticleCountScale(GraphicsPerformanceProfile profile) => profile switch
    {
        GraphicsPerformanceProfile.Full => 1.0,
        GraphicsPerformanceProfile.Balanced => 0.65,
        _ => 0.0
    };

    /// <summary>
    /// Optimizes a card's DropShadowEffect for the current hardware tier:
    /// - Tier 0 / low-end software rendering: removes the pixel-shader shadow completely so CPU doesn't stall.
    /// - Tier 1 &amp; 2: enforces RenderingBias.Performance and freezes the effect to eliminate change-tracking overhead.
    /// </summary>
    public static void ConfigureCardShadow(Border cardBorder)
    {
        if (CurrentProfile == GraphicsPerformanceProfile.SoftwareLowEnd)
        {
            if (cardBorder.Effect is not null)
                cardBorder.Effect = null;
            return;
        }

        if (cardBorder.Effect is DropShadowEffect shadow && !shadow.IsFrozen)
        {
            shadow.RenderingBias = RenderingBias.Performance;
            if (shadow.CanFreeze)
                shadow.Freeze();
        }
    }

    /// <summary>
    /// Creates a frozen RectangleGeometry clip to eliminate per-resize Freezable tracking overhead.
    /// </summary>
    public static RectangleGeometry CreateFrozenRoundedClip(double width, double height, double radius)
    {
        var rect = new RectangleGeometry(new Rect(0, 0, Math.Max(0, width), Math.Max(0, height)), radius, radius);
        rect.Freeze();
        return rect;
    }
}
