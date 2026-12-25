using System.Threading;
using System.Windows;
using BlueSoundPanel.Models;
using BlueSoundPanel.Services;
using BlueSoundPanel.UI;
using BlueSoundPanel.ViewModels;

namespace BlueSoundPanel;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\BlueSoundPanel_SingleInstance_v1";
    private const string ShowFlyoutEventName = @"Local\BlueSoundPanel_ShowFlyout_v1";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showSignalEvent;
    private CancellationTokenSource? _signalListenerCts;

    private AudioRoutingService? _audioService;
    private BluetoothDiscoveryAndPairingService? _bluetoothService;
    private ConnectionWatchdogService? _watchdogService;
    private FlyoutViewModel? _viewModel;
    private FlyoutWindow? _flyoutWindow;
    private TrayIconManager? _trayIcon;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ShowFlyoutEventName);
                existingEvent.Set();
            }
            catch
            {
            }

            Shutdown(0);
            return;
        }

        _showSignalEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowFlyoutEventName);
        StartSecondInstanceSignalListener();

        var settingsService = new SettingsAndStartupService();
        _audioService = new AudioRoutingService();
        _bluetoothService = new BluetoothDiscoveryAndPairingService();
        _watchdogService = new ConnectionWatchdogService(_bluetoothService, _audioService);
        _viewModel = new FlyoutViewModel(_bluetoothService, _audioService, _watchdogService, settingsService);
        _flyoutWindow = new FlyoutWindow(_viewModel);

        _trayIcon = new TrayIconManager(_viewModel.StartWithWindows);
        _trayIcon.LeftClicked += () => Dispatcher.BeginInvoke(() => _flyoutWindow.ToggleFlyout());
        _trayIcon.DisconnectClicked += () => _ = _watchdogService.DisconnectAsync();
        _trayIcon.ForceRepairClicked += () => _ = _watchdogService.ForceRepairAsync();
        _trayIcon.StartWithWindowsToggled += enabled => Dispatcher.BeginInvoke(() => _viewModel.StartWithWindows = enabled);
        _trayIcon.ExitClicked += () => Dispatcher.BeginInvoke(() => Shutdown());

        _viewModel.RequestShowFlyout += () => Dispatcher.BeginInvoke(() => _flyoutWindow.ShowFlyout());
        _viewModel.RequestExitApplication += () => Dispatcher.BeginInvoke(() => Shutdown());

        _watchdogService.StatusChanged += status =>
            Dispatcher.BeginInvoke(() => _trayIcon.UpdateVisualState(status.Phase, _bluetoothService.IsScanning, status.Message));
        _bluetoothService.ScanningStateChanged += scanning =>
            Dispatcher.BeginInvoke(() => _trayIcon.UpdateVisualState(_watchdogService.CurrentStatus.Phase, scanning,
                scanning ? "Scanning Bluetooth..." : _watchdogService.CurrentStatus.Message));

        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(FlyoutViewModel.StartWithWindows))
                _trayIcon.SyncStartupChecked(_viewModel.StartWithWindows);
        };

        _ = _viewModel.InitializeAsync();

        // Show flyout on manual launch unless started with --minimized
        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
            _flyoutWindow.ShowFlyout();
    }

    private void StartSecondInstanceSignalListener()
    {
        _signalListenerCts = new CancellationTokenSource();
        var ct = _signalListenerCts.Token;
        _ = Task.Run(() =>
        {
            while (!ct.IsCancellationRequested && _showSignalEvent is not null)
            {
                if (_showSignalEvent.WaitOne(500))
                {
                    Dispatcher.BeginInvoke(() => _flyoutWindow?.ShowFlyout());
                }
            }
        }, ct);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _signalListenerCts?.Cancel();
        _signalListenerCts?.Dispose();
        _showSignalEvent?.Dispose();

        _trayIcon?.Dispose();
        _viewModel?.Dispose();
        _watchdogService?.Dispose();
        _bluetoothService?.Dispose();
        _audioService?.Dispose();

        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();

        base.OnExit(e);
    }
}
