using System.Windows;
using BlueSoundPanel.Interop;
using BlueSoundPanel.ViewModels;

namespace BlueSoundPanel.UI;

public partial class FlyoutWindow : Window
{
    private readonly FlyoutViewModel _viewModel;
    private DateTimeOffset _lastHiddenAt = DateTimeOffset.MinValue;

    public FlyoutWindow(FlyoutViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        SourceInitialized += (_, _) => DwmInterop.ApplyWindows11FlyoutChrome(this);
        SizeChanged += (_, _) =>
        {
            if (IsVisible)
                DwmInterop.PositionAboveTray(this);
        };
        Deactivated += (_, _) =>
        {
            if (!_viewModel.IsPinnedOpen && !_viewModel.IsPinPromptVisible)
                HideFlyout();
        };
    }

    public void ToggleFlyout()
    {
        if (IsVisible)
        {
            HideFlyout();
            return;
        }

        // Guard against immediate re-open when clicking the tray icon triggered Deactivated 50ms prior.
        if ((DateTimeOffset.UtcNow - _lastHiddenAt).TotalMilliseconds < 220)
            return;

        ShowFlyout();
    }

    public void ShowFlyout()
    {
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
            DwmInterop.PositionAboveTray(this);
            Opacity = 1;
        }
        else
        {
            DwmInterop.PositionAboveTray(this);
        }

        Activate();
        Focus();
    }

    public void HideFlyout()
    {
        if (!IsVisible)
            return;

        _lastHiddenAt = DateTimeOffset.UtcNow;
        Hide();
    }
}
