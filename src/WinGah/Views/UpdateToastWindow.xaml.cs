using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinGah.Interop;
using WinGah.Services;

namespace WinGah.Views;

public partial class UpdateToastWindow : Window
{
    private UpdateReleaseInfo? _release;

    public event Func<UpdateReleaseInfo, IProgress<double>, Task<UpdateApplyResult>>? InstallRequested;
    public event Action<string>? LaterRequested;

    public UpdateToastWindow()
    {
        InitializeComponent();
        GraphicsPerformanceService.ConfigureCardShadow(CardShadowBorder);
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLongW(
                hwnd,
                NativeMethods.GWL_EXSTYLE,
                exStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST);
        };
    }

    private void OnClipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ToastClipGrid.Clip = GraphicsPerformanceService.CreateFrozenRoundedClip(e.NewSize.Width, e.NewSize.Height, 15);
    }

    public void ShowUpdate(UpdateReleaseInfo release)
    {
        _release = release;

        string verFa = PersianCalendarEngine.ToPersianDigits(release.TagName.TrimStart('v', 'V'));
        UpdateTitleText.Text = $"نسخه جدید {verFa} منتشر شد";
        UpdateSubtitleText.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
            ? "نسخه جدید روی گیت‌هاب آماده نصب است"
            : release.ReleaseNotes;
        UpdateVersionPill.Text = release.TagName;

        if (release.AssetSizeBytes > 0)
        {
            string flavor = release.IsStandaloneMatch ? "Standalone" : "Portable";
            string sizeStr = release.AssetSizeBytes >= 1024 * 1024
                ? $"{release.AssetSizeBytes / (1024.0 * 1024.0):F1} MB"
                : $"{release.AssetSizeBytes / 1024.0:F0} KB";
            UpdateSizePill.Text = $"{flavor} • {sizeStr}";
            UpdateSizePillBorder.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateSizePillBorder.Visibility = Visibility.Collapsed;
        }

        DownloadProgressPanel.Visibility = Visibility.Collapsed;
        ActionsGrid.IsEnabled = true;
        InstallBtn.Content = string.IsNullOrWhiteSpace(release.AssetDownloadUrl) ? "مشاهده ریلیز" : "آپدیت خودکار";
        ProgressFillBar.Width = 0;

        bool animate = GraphicsPerformanceService.ShouldAnimateWindows;
        Opacity = animate ? 0 : 1;
        ToastSlide.Y = 0;
        Show();
        UpdateLayout();

        Rect work = SystemParameters.WorkArea;
        Left = Math.Max(8, work.Right - ActualWidth - 4);
        Top = Math.Max(8, work.Bottom - ActualHeight - 4);

        if (animate)
        {
            var slide = new DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
            ToastSlide.BeginAnimation(TranslateTransform.YProperty, slide);
            BeginAnimation(OpacityProperty, fade);
        }
    }

    private async void OnUpdateNowClicked(object sender, RoutedEventArgs e)
    {
        if (_release is null) return;
        if (InstallRequested is null)
        {
            UpdateService.OpenUrl(_release.ReleaseUrl);
            DismissSmooth();
            return;
        }

        ActionsGrid.IsEnabled = false;
        DownloadProgressPanel.Visibility = Visibility.Visible;
        ProgressLabelText.Text = "در حال دانلود نسخه جدید...";
        ProgressPercentText.Text = $"{PersianCalendarEngine.ToPersianDigits(0)}٪";

        double maxBarW = Math.Max(100, ActualWidth - 54);
        var progress = new Progress<double>(pct =>
        {
            ProgressPercentText.Text = $"{PersianCalendarEngine.ToPersianDigits((int)Math.Round(pct))}٪";
            ProgressFillBar.Width = maxBarW * (pct / 100.0);
        });

        UpdateApplyResult result = await InstallRequested.Invoke(_release, progress);
        ProgressLabelText.Text = result.Message;

        if (!result.StartedRestart)
        {
            ActionsGrid.IsEnabled = true;
        }
    }

    private void OnOpenReleaseClicked(object sender, RoutedEventArgs e)
    {
        if (_release is not null)
            UpdateService.OpenUrl(_release.ReleaseUrl);
        DismissSmooth();
    }

    private void OnLaterClicked(object sender, RoutedEventArgs e)
    {
        if (_release is not null)
            LaterRequested?.Invoke(_release.TagName);
        DismissSmooth();
    }

    private void DismissSmooth()
    {
        if (!GraphicsPerformanceService.ShouldAnimateWindows)
        {
            Hide();
            return;
        }

        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(150));
        fade.Completed += (_, _) => Hide();
        BeginAnimation(OpacityProperty, fade);
    }
}
