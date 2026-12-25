using System.Runtime.InteropServices;
using BlueSoundPanel.Interop;
using BlueSoundPanel.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace BlueSoundPanel.Services;

public sealed class AudioRoutingService : IMMNotificationClient, IDisposable
{
    private static readonly PropertyKey PkeyDeviceContainerId =
        new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);

    private static readonly PropertyKey PkeyDeviceEnumeratorName =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 24);

    private readonly object _sync = new();
    private readonly MMDeviceEnumerator _enumerator;
    private MMDevice? _volumeDevice;
    private bool _disposed;

    public event Action? EndpointsChanged;
    public event Action<string>? DefaultPlaybackChanged;
    public event Action<float, bool>? VolumeChanged;

    public AudioRoutingService()
    {
        _enumerator = new MMDeviceEnumerator();
        _enumerator.RegisterEndpointNotificationCallback(this);
        AttachDefaultVolumeListener();
    }

    public IReadOnlyList<AudioEndpointInfo> GetPlaybackEndpoints(bool includeUnplugged = false)
    {
        lock (_sync)
        {
            if (_disposed)
                return Array.Empty<AudioEndpointInfo>();

            string? defaultMultimediaId = TryGetDefaultEndpointId(Role.Multimedia) ?? TryGetDefaultEndpointId(Role.Console);
            string? defaultCommsId = TryGetDefaultEndpointId(Role.Communications);

            var mask = includeUnplugged
                ? DeviceState.Active | DeviceState.Unplugged
                : DeviceState.Active;

            var result = new List<AudioEndpointInfo>();
            var collection = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, mask);
            foreach (var device in collection)
            {
                using (device)
                {
                    result.Add(ToEndpointInfo(device, defaultMultimediaId, defaultCommsId));
                }
            }

            return result
                .OrderByDescending(e => e.IsDefaultMultimedia)
                .ThenBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public HashSet<Guid> GetKnownBluetoothAudioContainerIds()
    {
        var containers = new HashSet<Guid>();
        foreach (var ep in GetPlaybackEndpoints(includeUnplugged: true))
        {
            if (ep.IsBluetooth && ep.ContainerId != Guid.Empty)
                containers.Add(ep.ContainerId);
        }
        return containers;
    }

    public string? GetDefaultPlaybackEndpointId(Role role = Role.Multimedia)
    {
        lock (_sync)
        {
            if (_disposed)
                return null;
            return TryGetDefaultEndpointId(role);
        }
    }

    public string? CaptureCurrentNonBluetoothOutputId()
    {
        var active = GetPlaybackEndpoints(includeUnplugged: false);
        var current = active.FirstOrDefault(e => e.IsDefaultMultimedia && !e.IsBluetooth);
        if (current is not null)
            return current.EndpointId;

        return active.FirstOrDefault(e => !e.IsBluetooth)?.EndpointId;
    }

    public async Task<(bool Success, string? Error)> SwitchToEndpointAndVerifyAsync(
        string endpointId,
        CancellationToken ct)
    {
        try
        {
            PolicyConfigInterop.SetDefaultEndpointForAllRoles(endpointId);

            // Windows 11 sometimes temporarily reverts default playback during Bluetooth profile bring-up.
            // Verify twice and re-assert if needed.
            foreach (int delayMs in new[] { 350, 1100 })
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);

                string? mediaId = GetDefaultPlaybackEndpointId(Role.Multimedia);
                string? commsId = GetDefaultPlaybackEndpointId(Role.Communications);

                if (!string.Equals(mediaId, endpointId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(commsId, endpointId, StringComparison.OrdinalIgnoreCase))
                {
                    PolicyConfigInterop.SetDefaultEndpointForAllRoles(endpointId);
                }
            }

            string? finalMedia = GetDefaultPlaybackEndpointId(Role.Multimedia);
            bool verified = string.Equals(finalMedia, endpointId, StringComparison.OrdinalIgnoreCase);
            return verified
                ? (true, null)
                : (false, "Default playback endpoint did not remain on target device.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<AudioEndpointInfo?> WaitForActiveBluetoothEndpointAsync(
        BluetoothDeviceInfo target,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var active = GetPlaybackEndpoints(includeUnplugged: false);
            var best = EndpointMatcher.SelectBestActiveEndpoint(target, active);
            if (best is not null)
                return best;

            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Handler() => signal.TrySetResult();

            EndpointsChanged += Handler;
            try
            {
                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    break;

                var waitSlice = remaining < TimeSpan.FromMilliseconds(450)
                    ? remaining
                    : TimeSpan.FromMilliseconds(450);

                await Task.WhenAny(signal.Task, Task.Delay(waitSlice, ct)).ConfigureAwait(false);
            }
            finally
            {
                EndpointsChanged -= Handler;
            }
        }

        return EndpointMatcher.SelectBestActiveEndpoint(target, GetPlaybackEndpoints(includeUnplugged: false));
    }

    public async Task<(bool Restored, string? EndpointName)> RestorePreviousOutputAsync(
        string? previousEndpointId,
        CancellationToken ct = default)
    {
        var active = GetPlaybackEndpoints(includeUnplugged: false);
        AudioEndpointInfo? target = null;

        if (!string.IsNullOrWhiteSpace(previousEndpointId))
        {
            target = active.FirstOrDefault(e =>
                string.Equals(e.EndpointId, previousEndpointId, StringComparison.OrdinalIgnoreCase));
        }

        target ??= active.FirstOrDefault(e => !e.IsBluetooth);

        if (target is null)
            return (false, null);

        var (ok, _) = await SwitchToEndpointAndVerifyAsync(target.EndpointId, ct).ConfigureAwait(false);
        return (ok, target.FriendlyName);
    }

    public (float VolumeScalar, bool IsMuted) GetCurrentVolumeState()
    {
        lock (_sync)
        {
            if (_disposed || _volumeDevice is null)
                return (0.5f, false);

            try
            {
                var vol = _volumeDevice.AudioEndpointVolume;
                return (vol.MasterVolumeLevelScalar, vol.Mute);
            }
            catch
            {
                return (0.5f, false);
            }
        }
    }

    public void SetMasterVolume(float scalar)
    {
        float clamped = Math.Clamp(scalar, 0f, 1f);
        lock (_sync)
        {
            if (_disposed || _volumeDevice is null)
                return;

            try
            {
                _volumeDevice.AudioEndpointVolume.MasterVolumeLevelScalar = clamped;
            }
            catch
            {
                AttachDefaultVolumeListener();
            }
        }
    }

    public void SetMuted(bool muted)
    {
        lock (_sync)
        {
            if (_disposed || _volumeDevice is null)
                return;

            try
            {
                _volumeDevice.AudioEndpointVolume.Mute = muted;
            }
            catch
            {
                AttachDefaultVolumeListener();
            }
        }
    }

    private string? TryGetDefaultEndpointId(Role role)
    {
        try
        {
            using var dev = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
            return dev.ID;
        }
        catch (COMException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static AudioEndpointInfo ToEndpointInfo(
        MMDevice device,
        string? defaultMultimediaId,
        string? defaultCommsId)
    {
        string friendlyName = SafeGet(() => device.FriendlyName, "Audio Output");
        string desc = SafeGet(() => device.DeviceFriendlyName, friendlyName);
        Guid containerId = ReadGuidProperty(device, PkeyDeviceContainerId);
        string enumeratorName = ReadStringProperty(device, PkeyDeviceEnumeratorName);

        bool isBluetooth =
            enumeratorName.Contains("BTH", StringComparison.OrdinalIgnoreCase) ||
            friendlyName.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
            friendlyName.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);

        int score = EndpointMatcher.ComputeStereoPreferenceScore(friendlyName, desc, out bool isHandsFree);

        var state = device.State switch
        {
            DeviceState.Active => AudioEndpointState.Active,
            DeviceState.Disabled => AudioEndpointState.Disabled,
            DeviceState.NotPresent => AudioEndpointState.NotPresent,
            DeviceState.Unplugged => AudioEndpointState.Unplugged,
            _ => AudioEndpointState.Unknown
        };

        return new AudioEndpointInfo(
            EndpointId: device.ID,
            FriendlyName: friendlyName,
            DeviceDescription: desc,
            ContainerId: containerId,
            State: state,
            IsDefaultMultimedia: string.Equals(device.ID, defaultMultimediaId, StringComparison.OrdinalIgnoreCase),
            IsDefaultCommunications: string.Equals(device.ID, defaultCommsId, StringComparison.OrdinalIgnoreCase),
            IsBluetooth: isBluetooth,
            IsHandsFree: isHandsFree,
            StereoPreferenceScore: score);
    }

    private static Guid ReadGuidProperty(MMDevice device, PropertyKey key)
    {
        try
        {
            var store = device.Properties;
            if (store.Contains(key))
            {
                object? val = store[key].Value;
                if (val is Guid g)
                    return g;
                if (val is string s && Guid.TryParse(s, out var parsed))
                    return parsed;
            }
        }
        catch
        {
            // Ignore unreadable PnP property.
        }
        return Guid.Empty;
    }

    private static string ReadStringProperty(MMDevice device, PropertyKey key)
    {
        try
        {
            var store = device.Properties;
            if (store.Contains(key) && store[key].Value is string s)
                return s;
        }
        catch
        {
            // Ignore unreadable PnP property.
        }
        return string.Empty;
    }

    private static T SafeGet<T>(Func<T> getter, T fallback)
    {
        try { return getter(); }
        catch { return fallback; }
    }

    private void AttachDefaultVolumeListener()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            DetachVolumeListenerUnsafe();
            try
            {
                _volumeDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _volumeDevice.AudioEndpointVolume.OnVolumeNotification += OnVolumeNotification;
                var vol = _volumeDevice.AudioEndpointVolume;
                VolumeChanged?.Invoke(vol.MasterVolumeLevelScalar, vol.Mute);
            }
            catch
            {
                _volumeDevice = null;
            }
        }
    }

    private void DetachVolumeListenerUnsafe()
    {
        if (_volumeDevice is null)
            return;

        try
        {
            _volumeDevice.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification;
        }
        catch
        {
            // Ignore COM disconnect errors.
        }

        try
        {
            _volumeDevice.Dispose();
        }
        catch
        {
            // Ignore dispose errors.
        }

        _volumeDevice = null;
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        VolumeChanged?.Invoke(data.MasterVolume, data.Muted);
    }

    // IMMNotificationClient callbacks (invoked on Windows MMCSS COM thread)
    public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        => EndpointsChanged?.Invoke();

    public void OnDeviceAdded(string pwstrDeviceId)
        => EndpointsChanged?.Invoke();

    public void OnDeviceRemoved(string deviceId)
        => EndpointsChanged?.Invoke();

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow != DataFlow.Render)
            return;

        if (role == Role.Multimedia || role == Role.Console)
            AttachDefaultVolumeListener();

        DefaultPlaybackChanged?.Invoke(defaultDeviceId ?? string.Empty);
        EndpointsChanged?.Invoke();
    }

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
        // Only refresh on container/friendly-name changes to avoid noise.
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;

            DetachVolumeListenerUnsafe();
            try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
            _enumerator.Dispose();
        }
    }
}
