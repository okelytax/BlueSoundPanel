using BlueSoundPanel.Interop;
using BlueSoundPanel.Models;
using NAudio.CoreAudioApi;

namespace BlueSoundPanel.Services;

public sealed class ConnectionWatchdogService : IDisposable
{
    private readonly BluetoothDiscoveryAndPairingService _bluetooth;
    private readonly AudioRoutingService _audio;
    private readonly object _gate = new();

    private CancellationTokenSource? _sessionCts;
    private Task? _loopTask;
    private WatchdogStatus _status = WatchdogStatus.IdleStatus;
    private DateTimeOffset? _lastAutoRepairAt;
    private bool _disposed;

    public WatchdogStatus CurrentStatus => _status;

    public Func<string, CancellationToken, Task<string?>> RequestPinAsync { get; set; } =
        (_, _) => Task.FromResult<string?>(null);

    public event Action<WatchdogStatus>? StatusChanged;
    public event Action<LogEntry>? LogAdded;

    public ConnectionWatchdogService(
        BluetoothDiscoveryAndPairingService bluetooth,
        AudioRoutingService audio)
    {
        _bluetooth = bluetooth;
        _audio = audio;
    }

    public async Task StartLockOnAsync(BluetoothDeviceInfo target)
    {
        await CancelActiveSessionAsync().ConfigureAwait(false);

        string? previousOutputId = _audio.CaptureCurrentNonBluetoothOutputId();
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            if (_disposed) return;
            _sessionCts = cts;
            _lastAutoRepairAt = null;
        }

        Log(LogLevel.Info, $"Locking onto '{target.Name}' ({target.MacAddress}) until Disconnect...");
        _loopTask = Task.Run(() => RunWatchdogLoopAsync(target, previousOutputId, forceRepairFirst: false, cts.Token), cts.Token);
    }

    public async Task ForceRepairAsync()
    {
        var current = _status;
        if (current.TargetDevice is null)
            return;

        var target = current.TargetDevice;
        string? previousOutputId = current.PreviousOutputEndpointId ?? _audio.CaptureCurrentNonBluetoothOutputId();

        await CancelActiveSessionAsync().ConfigureAwait(false);

        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            if (_disposed) return;
            _sessionCts = cts;
        }

        Log(LogLevel.Warning, $"Force Re-pair requested for '{target.Name}'...");
        _loopTask = Task.Run(() => RunWatchdogLoopAsync(target, previousOutputId, forceRepairFirst: true, cts.Token), cts.Token);
    }

    public async Task DisconnectAsync()
    {
        var snapshot = _status;
        if (!snapshot.IsActive || snapshot.TargetDevice is null)
            return;

        var target = snapshot.TargetDevice;
        string? previousOutputId = snapshot.PreviousOutputEndpointId;

        UpdateStatus(
            WatchdogStateMachine.NextPhase(snapshot.Phase, WatchdogEvent.DisconnectRequested),
            target,
            0,
            $"Disconnecting {target.Name}...",
            snapshot.ActiveEndpointName,
            previousOutputId);

        Log(LogLevel.Info, $"Disconnect requested for '{target.Name}'. Stopping watchdog...");
        await CancelActiveSessionAsync().ConfigureAwait(false);

        // Send KSPROPERTY_ONESHOT_DISCONNECT to all matching BT audio filters
        var allEndpoints = _audio.GetPlaybackEndpoints(includeUnplugged: true);
        var ksTargets = EndpointMatcher.FindKsTargetEndpoints(target, allEndpoints);
        int disconnectedCount = 0;
        foreach (var ep in ksTargets)
        {
            if (BtAudioKsInterop.TrySendDisconnect(ep.EndpointId, out _))
                disconnectedCount++;
        }

        if (disconnectedCount > 0)
            Log(LogLevel.Info, $"Sent Bluetooth audio disconnect to {disconnectedCount} filter(s).");

        // Restore previous non-Bluetooth playback device
        var (restored, restoredName) = await _audio.RestorePreviousOutputAsync(previousOutputId).ConfigureAwait(false);
        if (restored && !string.IsNullOrWhiteSpace(restoredName))
            Log(LogLevel.Success, $"Restored default audio output to '{restoredName}'.");

        UpdateStatus(WatchdogPhase.Idle, null, 0, "Idle", null, null);
    }

    private async Task RunWatchdogLoopAsync(
        BluetoothDeviceInfo initialTarget,
        string? previousOutputId,
        bool forceRepairFirst,
        CancellationToken ct)
    {
        var target = initialTarget;
        int consecutiveFailures = 0;
        var phase = forceRepairFirst
            ? WatchdogPhase.ForceRepairing
            : target.IsPaired
                ? WatchdogPhase.Connecting
                : WatchdogPhase.Pairing;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (phase == WatchdogPhase.ForceRepairing)
                {
                    UpdateStatus(phase, target, consecutiveFailures, $"Unpairing '{target.Name}'...", null, previousOutputId);
                    var (unpaired, unpairMsg) = await _bluetooth.UnpairDeviceAsync(target, ct).ConfigureAwait(false);
                    Log(unpaired ? LogLevel.Info : LogLevel.Warning, $"Unpair: {unpairMsg}");
                    target.IsPaired = false;
                    target.ContainerId = Guid.Empty;

                    UpdateStatus(phase, target, consecutiveFailures, $"Waiting for '{target.Name}' in pairing mode...", null, previousOutputId);
                    var found = await _bluetooth.FindAdvertisingDeviceByMacAsync(target.MacAddress, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                    if (found is not null)
                    {
                        target = found;
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.ForceRepairDiscovered);
                        Log(LogLevel.Info, $"Detected '{target.Name}' advertising; starting fresh pair...");
                    }
                    else
                    {
                        consecutiveFailures++;
                        Log(LogLevel.Warning, $"Did not see '{target.Name}' advertising yet (put device in pairing mode). Retrying...");
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.PairFailed);
                    }
                    continue;
                }

                if (phase == WatchdogPhase.AutoRepairing)
                {
                    _lastAutoRepairAt = DateTimeOffset.UtcNow;
                    UpdateStatus(phase, target, consecutiveFailures, $"Auto re-pairing stale bond for '{target.Name}'...", null, previousOutputId);
                    Log(LogLevel.Warning, $"Tiered Auto Re-pair: '{target.Name}' is advertising after {consecutiveFailures} failures. Unpairing & re-pairing...");

                    var (_, unpairMsg) = await _bluetooth.UnpairDeviceAsync(target, ct).ConfigureAwait(false);
                    Log(LogLevel.Info, $"Auto Re-pair unpair: {unpairMsg}");
                    target.IsPaired = false;
                    target.ContainerId = Guid.Empty;

                    var redetected = await _bluetooth.FindAdvertisingDeviceByMacAsync(target.MacAddress, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
                    if (redetected is not null)
                    {
                        target = redetected;
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.AutoRepairUnpaired);
                    }
                    else
                    {
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.PairFailed);
                    }
                    continue;
                }

                if (phase == WatchdogPhase.Pairing)
                {
                    UpdateStatus(phase, target, consecutiveFailures, $"Pairing '{target.Name}'...", null, previousOutputId);
                    var (paired, pairMsg, updated) = await _bluetooth.PairDeviceAsync(target, RequestPinAsync, ct).ConfigureAwait(false);
                    if (paired)
                    {
                        if (updated is not null)
                            target = updated;
                        target.IsPaired = true;
                        Log(LogLevel.Success, $"Paired '{target.Name}': {pairMsg}");
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.PairSucceeded);
                    }
                    else
                    {
                        consecutiveFailures++;
                        Log(LogLevel.Warning, $"Pairing attempt #{consecutiveFailures} failed: {pairMsg}");
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.PairFailed);
                    }
                    continue;
                }

                if (phase == WatchdogPhase.Connecting)
                {
                    UpdateStatus(phase, target, consecutiveFailures, $"Connecting Bluetooth audio to '{target.Name}'...", null, previousOutputId);

                    bool anySignalSent = false;

                    // Refresh paired metadata in case ContainerId populated after pairing
                    var pairedSnapshot = await _bluetooth.RefreshPairedDevicesAsync(_audio.GetKnownBluetoothAudioContainerIds(), ct).ConfigureAwait(false);
                    var refreshed = pairedSnapshot.FirstOrDefault(d =>
                        string.Equals(d.MacAddress, target.MacAddress, StringComparison.OrdinalIgnoreCase));
                    if (refreshed is not null)
                        target = refreshed;

                    // 1. Primary path: KSPROPERTY_ONESHOT_RECONNECT on Bluetooth audio filters
                    var allEndpoints = _audio.GetPlaybackEndpoints(includeUnplugged: true);
                    var ksTargets = EndpointMatcher.FindKsTargetEndpoints(target, allEndpoints);
                    foreach (var ep in ksTargets)
                    {
                        if (BtAudioKsInterop.TrySendReconnect(ep.EndpointId, out _))
                        {
                            anySignalSent = true;
                            Log(LogLevel.Info, $"Sent KS reconnect to '{ep.FriendlyName}'.");
                        }
                    }

                    // 2. Fallback / complement: WinRT RFCOMM/GATT uncached wake (critical right after fresh pairing or LE Audio)
                    if (!anySignalSent)
                    {
                        bool woke = await _bluetooth.TryWakeBluetoothLinkAsync(target, ct).ConfigureAwait(false);
                        if (woke)
                        {
                            anySignalSent = true;
                            Log(LogLevel.Info, $"Triggered WinRT Bluetooth link wake for '{target.Name}'.");
                        }
                    }

                    // Even if KS/WinRT returned false, Windows may already be bringing up the endpoint right after pairing.
                    phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.LinkInitiated);
                    continue;
                }

                if (phase == WatchdogPhase.WaitingForEndpoint)
                {
                    UpdateStatus(phase, target, consecutiveFailures, $"Waiting for '{target.Name}' Stereo audio endpoint...", null, previousOutputId);
                    var endpoint = await _audio.WaitForActiveBluetoothEndpointAsync(target, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
                    if (endpoint is null)
                    {
                        consecutiveFailures++;
                        Log(LogLevel.Warning, $"Audio endpoint for '{target.Name}' did not become active (attempt #{consecutiveFailures}).");
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.EndpointTimeout);
                        continue;
                    }

                    phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.EndpointReady);
                    UpdateStatus(phase, target, consecutiveFailures, $"Switching Windows audio to '{endpoint.FriendlyName}'...", endpoint.FriendlyName, previousOutputId);

                    var (switched, switchErr) = await _audio.SwitchToEndpointAndVerifyAsync(endpoint.EndpointId, ct).ConfigureAwait(false);
                    if (!switched)
                    {
                        consecutiveFailures++;
                        Log(LogLevel.Warning, $"Audio switch verification failed: {switchErr}");
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.AudioSwitchFailed);
                        continue;
                    }

                    consecutiveFailures = 0;
                    phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.AudioSwitchVerified);
                    string profileTag = endpoint.IsHandsFree ? "Hands-Free" : "Stereo";
                    Log(LogLevel.Success, $"Locked onto '{target.Name}' -> '{endpoint.FriendlyName}' ({profileTag} Active).");
                    UpdateStatus(phase, target, 0, $"Locked On • {profileTag} Active", endpoint.FriendlyName, previousOutputId);

                    // Monitor continuously until drop or Disconnect
                    await MonitorLockedConnectionAsync(target, endpoint.EndpointId, endpoint.FriendlyName, previousOutputId, ct).ConfigureAwait(false);
                    consecutiveFailures = 1;
                    Log(LogLevel.Warning, $"Connection or audio endpoint lost for '{target.Name}'. Reconnecting...");
                    phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.ConnectionDropped);
                    continue;
                }

                if (phase == WatchdogPhase.Reconnecting)
                {
                    // Tiered Auto Re-pair check after >=3 failures
                    if (target.IsPaired && consecutiveFailures >= WatchdogStateMachine.AutoRepairFailureThreshold)
                    {
                        UpdateStatus(phase, target, consecutiveFailures, $"Checking if '{target.Name}' is advertising to auto re-pair...", null, previousOutputId);
                        var adv = await _bluetooth.FindAdvertisingDeviceByMacAsync(target.MacAddress, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
                        bool isAdvertising = adv is not null;

                        if (WatchdogStateMachine.ShouldTriggerAutoRepair(
                            consecutiveFailures,
                            isAdvertising,
                            DateTimeOffset.UtcNow,
                            _lastAutoRepairAt))
                        {
                            phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.AutoRepairTriggered);
                            continue;
                        }
                    }

                    var backoff = WatchdogStateMachine.ComputeBackoffDelay(consecutiveFailures);
                    UpdateStatus(
                        phase,
                        target,
                        consecutiveFailures,
                        $"Reconnecting to '{target.Name}' (attempt {consecutiveFailures + 1} in {backoff.TotalSeconds:0.#}s)...",
                        null,
                        previousOutputId);

                    await Task.Delay(backoff, ct).ConfigureAwait(false);

                    // If currently unpaired (e.g., first pair failed), try finding & pairing again
                    if (!target.IsPaired)
                    {
                        var adv = await _bluetooth.FindAdvertisingDeviceByMacAsync(target.MacAddress, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                        if (adv is not null)
                        {
                            target = adv;
                            phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.StartUnpaired);
                        }
                        else
                        {
                            consecutiveFailures++;
                        }
                    }
                    else
                    {
                        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.BackoffElapsed);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown via Disconnect or target switch.
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Watchdog unexpected error: {ex.Message}");
            UpdateStatus(WatchdogPhase.Idle, null, 0, "Idle", null, null);
        }
    }

    private async Task MonitorLockedConnectionAsync(
        BluetoothDeviceInfo target,
        string activeEndpointId,
        string activeEndpointName,
        string? previousOutputId,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var wakeup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnAudioChanged() => wakeup.TrySetResult();

            _audio.EndpointsChanged += OnAudioChanged;
            try
            {
                await Task.WhenAny(wakeup.Task, Task.Delay(TimeSpan.FromSeconds(4), ct)).ConfigureAwait(false);
            }
            finally
            {
                _audio.EndpointsChanged -= OnAudioChanged;
            }

            ct.ThrowIfCancellationRequested();

            var activeEndpoints = _audio.GetPlaybackEndpoints(includeUnplugged: false);
            var best = EndpointMatcher.SelectBestActiveEndpoint(target, activeEndpoints);

            // Endpoint disappeared -> dropped!
            if (best is null)
                return;

            // If Stereo endpoint just came online while we were on Hands-Free, upgrade seamlessly!
            if (!string.Equals(best.EndpointId, activeEndpointId, StringComparison.OrdinalIgnoreCase) &&
                !best.IsHandsFree)
            {
                Log(LogLevel.Info, $"Upgrading audio endpoint to Stereo: '{best.FriendlyName}'.");
                var (upgraded, _) = await _audio.SwitchToEndpointAndVerifyAsync(best.EndpointId, ct).ConfigureAwait(false);
                if (upgraded)
                {
                    activeEndpointId = best.EndpointId;
                    activeEndpointName = best.FriendlyName;
                    UpdateStatus(WatchdogPhase.LockedConnected, target, 0, "Locked On • Stereo Active", activeEndpointName, previousOutputId);
                }
            }

            // Guard against Windows hijacking default playback away from our locked-on endpoint
            string? currentDefault = _audio.GetDefaultPlaybackEndpointId(Role.Multimedia);
            if (!string.Equals(currentDefault, activeEndpointId, StringComparison.OrdinalIgnoreCase))
            {
                Log(LogLevel.Info, $"Re-asserting default audio output to '{activeEndpointName}'.");
                await _audio.SwitchToEndpointAndVerifyAsync(activeEndpointId, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task CancelActiveSessionAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_gate)
        {
            cts = _sessionCts;
            task = _loopTask;
            _sessionCts = null;
            _loopTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        if (task is not null)
        {
            try
            {
                await Task.WhenAny(task, Task.Delay(2000)).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private void UpdateStatus(
        WatchdogPhase phase,
        BluetoothDeviceInfo? target,
        int failures,
        string message,
        string? endpointName,
        string? previousOutputId)
    {
        var next = new WatchdogStatus(phase, target, failures, message, endpointName, previousOutputId);
        _status = next;
        StatusChanged?.Invoke(next);
    }

    private void Log(LogLevel level, string message)
    {
        LogAdded?.Invoke(new LogEntry(DateTimeOffset.UtcNow, level, message));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sessionCts?.Cancel();
        _sessionCts?.Dispose();
    }
}
