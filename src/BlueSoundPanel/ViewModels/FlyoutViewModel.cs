using System.Collections.ObjectModel;
using System.Windows;
using BlueSoundPanel.Models;
using BlueSoundPanel.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueSoundPanel.ViewModels;

public sealed partial class BluetoothDeviceItemViewModel : ObservableObject
{
    public BluetoothDeviceInfo Model { get; }

    public string Name => Model.Name;
    public string MacAddress => Model.MacAddress;
    public string ProtocolBadge => Model.ProtocolBadge;
    public string StatusSummary => Model.StatusSummary;
    public bool IsPaired => Model.IsPaired;
    public bool IsConnected => Model.IsConnected;

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private bool _isActiveTarget;

    public string ActionLabel => IsActiveTarget
        ? "Locked"
        : IsPaired
            ? "Connect"
            : "Pair";

    public string FavoriteGlyph => IsFavorite ? "★" : "☆";

    public BluetoothDeviceItemViewModel(BluetoothDeviceInfo model, bool isFavorite, bool isActiveTarget)
    {
        Model = model;
        _isFavorite = isFavorite;
        _isActiveTarget = isActiveTarget;
    }

    partial void OnIsFavoriteChanged(bool value)
    {
        Model.IsFavorite = value;
        OnPropertyChanged(nameof(FavoriteGlyph));
    }

    partial void OnIsActiveTargetChanged(bool value)
    {
        OnPropertyChanged(nameof(ActionLabel));
    }
}

public sealed partial class FlyoutViewModel : ObservableObject, IDisposable
{
    private const int MaxLogEntries = 60;

    private readonly BluetoothDiscoveryAndPairingService _bluetooth;
    private readonly AudioRoutingService _audio;
    private readonly ConnectionWatchdogService _watchdog;
    private readonly SettingsAndStartupService _settingsService;
    private readonly AppSettings _settings;

    private IReadOnlyList<BluetoothDeviceInfo> _latestBluetoothSnapshot = Array.Empty<BluetoothDeviceInfo>();
    private TaskCompletionSource<string?>? _pendingPinTcs;
    private bool _updatingVolumeFromSystem;
    private bool _disposed;

    public ObservableCollection<BluetoothDeviceItemViewModel> BluetoothDevices { get; } = new();
    public ObservableCollection<AudioEndpointInfo> PlaybackOutputs { get; } = new();
    public ObservableCollection<LogEntry> ActivityLog { get; } = new();

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _audioOnlyFilter;

    [ObservableProperty]
    private bool _isPinnedOpen;

    [ObservableProperty]
    private bool _isLogExpanded;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _isWatchdogActive;

    [ObservableProperty]
    private WatchdogPhase _watchdogPhase = WatchdogPhase.Idle;

    [ObservableProperty]
    private string _watchdogTargetName = string.Empty;

    [ObservableProperty]
    private string _watchdogStatusText = "Ready";

    [ObservableProperty]
    private string _watchdogActiveEndpoint = string.Empty;

    [ObservableProperty]
    private double _masterVolume = 50;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isPinPromptVisible;

    [ObservableProperty]
    private string _pinPromptDeviceName = string.Empty;

    [ObservableProperty]
    private string _pinInput = string.Empty;

    public string ScanButtonText => IsScanning ? "Stop Scan" : "Scan Bluetooth";
    public string MuteGlyph => IsMuted || MasterVolume <= 0.5 ? "🔇" : MasterVolume < 50 ? "🔉" : "🔊";
    public string VolumePercentText => $"{Math.Round(MasterVolume)}%";
    public string PinGlyph => IsPinnedOpen ? "📌" : "📍";
    public bool HasNoBluetoothDevices => BluetoothDevices.Count == 0;

    public event Action? RequestShowFlyout;
    public event Action? RequestExitApplication;

    public FlyoutViewModel(
        BluetoothDiscoveryAndPairingService bluetooth,
        AudioRoutingService audio,
        ConnectionWatchdogService watchdog,
        SettingsAndStartupService settingsService)
    {
        _bluetooth = bluetooth;
        _audio = audio;
        _watchdog = watchdog;
        _settingsService = settingsService;
        _settings = settingsService.Load();

        _audioOnlyFilter = _settings.AudioOnlyFilter;
        _startWithWindows = _settingsService.IsStartWithWindowsEnabled();

        _bluetooth.DevicesUpdated += OnBluetoothDevicesUpdated;
        _bluetooth.ScanningStateChanged += OnScanningStateChanged;
        _bluetooth.LogMessage += (level, msg) => AppendLog(new LogEntry(DateTimeOffset.UtcNow, level, msg));

        _audio.EndpointsChanged += OnAudioEndpointsChanged;
        _audio.VolumeChanged += OnSystemVolumeChanged;

        _watchdog.StatusChanged += OnWatchdogStatusChanged;
        _watchdog.LogAdded += AppendLog;
        _watchdog.RequestPinAsync = PromptForPinAsync;

        BluetoothDevices.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoBluetoothDevices));

        SyncVolumeFromSystem();
        RefreshPlaybackOutputs();
    }

    public async Task InitializeAsync()
    {
        AppendLog(new LogEntry(DateTimeOffset.UtcNow, LogLevel.Info, "BlueSoundPanel ready."));
        await RefreshPairedAsync().ConfigureAwait(false);
    }

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(ScanButtonText));
    }

    partial void OnIsPinnedOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(PinGlyph));
    }

    partial void OnAudioOnlyFilterChanged(bool value)
    {
        _settings.AudioOnlyFilter = value;
        _settingsService.Save(_settings);
        RebuildBluetoothCollection();
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (!_settingsService.SetStartWithWindows(value, out string? error))
        {
            AppendLog(new LogEntry(DateTimeOffset.UtcNow, LogLevel.Error, $"Startup toggle failed: {error}"));
            _startWithWindows = _settingsService.IsStartWithWindowsEnabled();
            OnPropertyChanged(nameof(StartWithWindows));
        }
        else
        {
            AppendLog(new LogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Info,
                value ? "Enabled Start with Windows." : "Disabled Start with Windows."));
        }
    }

    partial void OnMasterVolumeChanged(double value)
    {
        OnPropertyChanged(nameof(VolumePercentText));
        OnPropertyChanged(nameof(MuteGlyph));

        if (_updatingVolumeFromSystem)
            return;

        _audio.SetMasterVolume((float)(value / 100.0));
        if (IsMuted && value > 0)
            _audio.SetMuted(false);
    }

    partial void OnIsMutedChanged(bool value)
    {
        OnPropertyChanged(nameof(MuteGlyph));
    }

    [RelayCommand]
    private void ToggleScan()
    {
        if (IsScanning)
        {
            _bluetooth.StopScan();
        }
        else
        {
            _bluetooth.StartScan(_audio.GetKnownBluetoothAudioContainerIds());
        }
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        RefreshPlaybackOutputs();
        await RefreshPairedAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task ConnectDeviceAsync(BluetoothDeviceItemViewModel? item)
    {
        if (item is null)
            return;

        if (IsScanning)
            _bluetooth.StopScan();

        _settings.LastTargetMacAddress = item.MacAddress;
        _settingsService.Save(_settings);

        await _watchdog.StartLockOnAsync(item.Model).ConfigureAwait(false);
    }

    [RelayCommand]
    private void ToggleFavorite(BluetoothDeviceItemViewModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.MacAddress))
            return;

        if (_settings.FavoriteMacAddresses.Contains(item.MacAddress))
            _settings.FavoriteMacAddresses.Remove(item.MacAddress);
        else
            _settings.FavoriteMacAddresses.Add(item.MacAddress);

        _settingsService.Save(_settings);
        RebuildBluetoothCollection();
    }

    [RelayCommand]
    private async Task ForceRepairAsync()
    {
        await _watchdog.ForceRepairAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        await _watchdog.DisconnectAsync().ConfigureAwait(false);
        await RefreshPairedAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SelectPlaybackOutputAsync(AudioEndpointInfo? endpoint)
    {
        if (endpoint is null)
            return;

        var (ok, err) = await _audio.SwitchToEndpointAndVerifyAsync(endpoint.EndpointId, CancellationToken.None).ConfigureAwait(false);
        AppendLog(new LogEntry(
            DateTimeOffset.UtcNow,
            ok ? LogLevel.Success : LogLevel.Warning,
            ok ? $"Switched audio output to '{endpoint.FriendlyName}'." : $"Audio switch failed: {err}"));
        RefreshPlaybackOutputs();
    }

    [RelayCommand]
    private void ToggleMute()
    {
        bool next = !IsMuted;
        _audio.SetMuted(next);
        IsMuted = next;
    }

    [RelayCommand]
    private void TogglePinOpen()
    {
        IsPinnedOpen = !IsPinnedOpen;
    }

    [RelayCommand]
    private void ToggleLogExpanded()
    {
        IsLogExpanded = !IsLogExpanded;
    }

    [RelayCommand]
    private void SubmitPin()
    {
        // Security: grab PIN and clear UI field immediately; never log PIN value.
        string pin = PinInput.Trim();
        PinInput = string.Empty;
        IsPinPromptVisible = false;
        _pendingPinTcs?.TrySetResult(pin);
        _pendingPinTcs = null;
    }

    [RelayCommand]
    private void CancelPin()
    {
        PinInput = string.Empty;
        IsPinPromptVisible = false;
        _pendingPinTcs?.TrySetResult(null);
        _pendingPinTcs = null;
    }

    [RelayCommand]
    private void ExitApplication()
    {
        RequestExitApplication?.Invoke();
    }

    private async Task RefreshPairedAsync()
    {
        try
        {
            await _bluetooth.RefreshPairedDevicesAsync(_audio.GetKnownBluetoothAudioContainerIds()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppendLog(new LogEntry(DateTimeOffset.UtcNow, LogLevel.Warning, $"Paired device refresh warning: {ex.Message}"));
        }
    }

    private void OnBluetoothDevicesUpdated(IReadOnlyList<BluetoothDeviceInfo> snapshot)
    {
        _latestBluetoothSnapshot = snapshot;
        RunOnUi(RebuildBluetoothCollection);
    }

    private void OnScanningStateChanged(bool scanning)
    {
        RunOnUi(() => IsScanning = scanning);
    }

    private void OnAudioEndpointsChanged()
    {
        RunOnUi(RefreshPlaybackOutputs);
    }

    private void OnSystemVolumeChanged(float scalar, bool muted)
    {
        RunOnUi(() =>
        {
            _updatingVolumeFromSystem = true;
            try
            {
                MasterVolume = Math.Round(scalar * 100.0, 1);
                IsMuted = muted;
            }
            finally
            {
                _updatingVolumeFromSystem = false;
            }
        });
    }

    private void OnWatchdogStatusChanged(WatchdogStatus status)
    {
        RunOnUi(() =>
        {
            IsWatchdogActive = status.IsActive;
            WatchdogPhase = status.Phase;
            WatchdogTargetName = status.TargetDevice?.Name ?? string.Empty;
            WatchdogStatusText = status.Message;
            WatchdogActiveEndpoint = status.ActiveEndpointName ?? string.Empty;
            RebuildBluetoothCollection();
        });
    }

    private void RebuildBluetoothCollection()
    {
        string? lockedMac = _watchdog.CurrentStatus.IsActive
            ? _watchdog.CurrentStatus.TargetDevice?.MacAddress
            : null;

        var filtered = _latestBluetoothSnapshot
            .Where(d =>
                !AudioOnlyFilter ||
                d.IsAudioCapable ||
                _settings.FavoriteMacAddresses.Contains(d.MacAddress) ||
                (!string.IsNullOrEmpty(lockedMac) && string.Equals(d.MacAddress, lockedMac, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(d => !string.IsNullOrEmpty(lockedMac) && string.Equals(d.MacAddress, lockedMac, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => _settings.FavoriteMacAddresses.Contains(d.MacAddress))
            .ThenByDescending(d => d.IsConnected)
            .ThenByDescending(d => d.IsPaired)
            .ThenByDescending(d => d.IsAdvertising)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        BluetoothDevices.Clear();
        foreach (var dev in filtered)
        {
            bool isFav = _settings.FavoriteMacAddresses.Contains(dev.MacAddress);
            bool isTarget = !string.IsNullOrEmpty(lockedMac) &&
                            string.Equals(dev.MacAddress, lockedMac, StringComparison.OrdinalIgnoreCase);
            BluetoothDevices.Add(new BluetoothDeviceItemViewModel(dev, isFav, isTarget));
        }
    }

    private void RefreshPlaybackOutputs()
    {
        var active = _audio.GetPlaybackEndpoints(includeUnplugged: false);
        PlaybackOutputs.Clear();
        foreach (var ep in active)
            PlaybackOutputs.Add(ep);
    }

    private void SyncVolumeFromSystem()
    {
        var (scalar, muted) = _audio.GetCurrentVolumeState();
        OnSystemVolumeChanged(scalar, muted);
    }

    private async Task<string?> PromptForPinAsync(string deviceName, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingPinTcs = tcs;

        RunOnUi(() =>
        {
            PinPromptDeviceName = deviceName;
            PinInput = string.Empty;
            IsPinPromptVisible = true;
            RequestShowFlyout?.Invoke();
        });

        using var reg = ct.Register(() =>
        {
            tcs.TrySetCanceled(ct);
            RunOnUi(() =>
            {
                PinInput = string.Empty;
                IsPinPromptVisible = false;
            });
        });

        return await tcs.Task.ConfigureAwait(false);
    }

    private void AppendLog(LogEntry entry)
    {
        RunOnUi(() =>
        {
            ActivityLog.Insert(0, entry);
            while (ActivityLog.Count > MaxLogEntries)
                ActivityLog.RemoveAt(ActivityLog.Count - 1);
        });
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bluetooth.DevicesUpdated -= OnBluetoothDevicesUpdated;
        _bluetooth.ScanningStateChanged -= OnScanningStateChanged;
        _audio.EndpointsChanged -= OnAudioEndpointsChanged;
        _audio.VolumeChanged -= OnSystemVolumeChanged;
        _watchdog.StatusChanged -= OnWatchdogStatusChanged;
        _watchdog.LogAdded -= AppendLog;
    }
}
