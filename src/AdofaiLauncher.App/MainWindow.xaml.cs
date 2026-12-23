using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AdofaiLauncher.App.ViewModels;

namespace AdofaiLauncher.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _errorTimer;
    private MainViewModel? _attachedVm;

    public MainWindow()
    {
        InitializeComponent();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _toastTimer.Tick += (_, _) => HideToast();

        _errorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _errorTimer.Tick += (_, _) => HideErrorBanner();

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_attachedVm is not null)
        {
            _attachedVm.StatusToastRequested -= ShowToast;
            _attachedVm.ErrorBannerRequested -= ShowErrorBanner;
        }

        _attachedVm = DataContext as MainViewModel;
        if (_attachedVm is not null)
        {
            _attachedVm.StatusToastRequested += ShowToast;
            _attachedVm.ErrorBannerRequested += ShowErrorBanner;
        }
    }

    private void ShowErrorBanner(string _)
    {
        _errorTimer.Stop();
        _errorTimer.Interval = _attachedVm?.HasErrorBannerAction == true
            ? TimeSpan.FromSeconds(12)
            : TimeSpan.FromSeconds(4.5);
        ErrorBanner.BeginAnimation(OpacityProperty, null);
        ErrorBanner.Opacity = 1;
        _errorTimer.Start();
    }

    private void HideErrorBanner()
    {
        _errorTimer.Stop();
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (ErrorBanner.Opacity < 0.05 && _attachedVm is not null)
            {
                _attachedVm.ErrorMessage = string.Empty;
                _attachedVm.ShowInstallBridgeInErrorBanner = false;
                _attachedVm.ShowInstallUmmInErrorBanner = false;
            }
            ErrorBanner.BeginAnimation(OpacityProperty, null);
            ErrorBanner.Opacity = 1;
        };
        ErrorBanner.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void ShowToast(string message)
    {
        _toastTimer.Stop();
        StatusToastText.Text = message;
        StatusToast.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slideUp = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        StatusToast.BeginAnimation(OpacityProperty, fadeIn);
        StatusToastTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideUp);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();

        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var slideDown = new DoubleAnimation(10, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        fadeOut.Completed += (_, _) =>
        {
            if (StatusToast.Opacity < 0.05)
                StatusToast.Visibility = Visibility.Collapsed;
        };

        StatusToast.BeginAnimation(OpacityProperty, fadeOut);
        StatusToastTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideDown);
    }

    private void ProgressOverlay_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        _attachedVm?.DismissProgress();

    private void StatusToast_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        HideToast();

    private void ModAssetListBox_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_attachedVm?.ConfirmModAssetModalCommand.CanExecute(null) == true)
            _attachedVm.ConfirmModAssetModalCommand.Execute(null);
    }

    private void SteamCmdConsoleBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox box)
            box.ScrollToEnd();
    }

    private void SteamCmdPlainInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            SendEmbeddedSteamCmdInput();
        }
    }

    private void SteamCmdPasswordInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            SendEmbeddedSteamCmdInput();
        }
    }

    private void SteamCmdSendButton_Click(object sender, RoutedEventArgs e) =>
        SendEmbeddedSteamCmdInput();

    private void SendEmbeddedSteamCmdInput()
    {
        if (_attachedVm is null)
            return;

        if (_attachedVm.IsSteamCmdPasswordMode)
        {
            var secret = SteamCmdPasswordInput.Password;
            SteamCmdPasswordInput.Clear();
            _attachedVm.SendSteamCmdInput(secret, isSecret: true);
        }
        else
        {
            _attachedVm.SendSteamCmdInputCommand.Execute(null);
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaxRestoreButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) =>
        Close();

    private void Window_StateChanged(object sender, EventArgs e)
    {
        var isMaximized = WindowState == WindowState.Maximized;
        if (isMaximized)
        {
            var insetX = SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.FixedFrameVerticalBorderWidth;
            var insetY = SystemParameters.WindowResizeBorderThickness.Top + SystemParameters.FixedFrameHorizontalBorderHeight;
            SidebarColumn.Width = new GridLength(224 + insetX);
            SidebarBorder.Padding = new Thickness(insetX, insetY, 0, insetY);
            SidebarBorder.BorderThickness = new Thickness(0);
            ContentShellBorder.Padding = new Thickness(0, insetY, insetX, insetY);
            ContentShellBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            SidebarColumn.Width = new GridLength(224);
            SidebarBorder.Padding = new Thickness(0);
            SidebarBorder.BorderThickness = new Thickness(1, 1, 0, 1);
            ContentShellBorder.Padding = new Thickness(0);
            ContentShellBorder.BorderThickness = new Thickness(0, 1, 1, 1);
        }

        MaxRestoreBtn.Content = isMaximized ? "❐" : "□";
    }
}
