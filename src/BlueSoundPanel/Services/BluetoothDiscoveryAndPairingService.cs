using System.Collections.Concurrent;
using BlueSoundPanel.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace BlueSoundPanel.Services;

public sealed class BluetoothDiscoveryAndPairingService : IDisposable
{
    private const string ClassicProtocolGuid = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
    private const string LeProtocolGuid = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}";

    private const string BothProtocolsAqs =
        $"System.Devices.Aep.ProtocolId:=\"{ClassicProtocolGuid}\" OR System.Devices.Aep.ProtocolId:=\"{LeProtocolGuid}\"";

    private const string PairedOnlyAqs =
        $"({BothProtocolsAqs}) AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";

    private static readonly string[] RequestedProperties =
    {
        "System.Devices.Aep.DeviceAddress",
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.IsPaired",
        "System.Devices.Aep.CanPair",
        "System.Devices.Aep.IsPresent",
        "System.Devices.Aep.ProtocolId",
        "System.Devices.Aep.Category",
        "System.Devices.Aep.SignalStrength",
        "System.Devices.Aep.Bluetooth.Le.IsConnectable",
        "System.Devices.ContainerId"
    };

    private static readonly string[] AudioCategoryKeywords =
    {
        "audio", "headphone", "headset", "speaker", "earbud", "earphone", "hearing", "multimedia", "hifi"
    };

    private static readonly string[] AudioNameHints =
    {
        "airpods", "buds", "pods", "headphone", "headset", "speaker", "soundbar",
        "shokz", "bose", "sony wh", "sony wf", "jbl", "beats", "sennheiser", "anker",
        "soundcore", "marshall", "sonos", "b&o", "jabra", "earfun", "openrun", "openswim"
    };

    private readonly object _watcherLock = new();
    private readonly ConcurrentDictionary<string, DeviceInformation> _rawById = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _scanWatcher;
    private CancellationTokenSource? _scanTimeoutCts;
    private HashSet<Guid> _knownAudioContainers = new();
    private bool _disposed;

    public bool IsScanning { get; private set; }

    public event Action<IReadOnlyList<BluetoothDeviceInfo>>? DevicesUpdated;
    public event Action<bool>? ScanningStateChanged;
    public event Action<LogLevel, string>? LogMessage;

    public async Task<IReadOnlyList<BluetoothDeviceInfo>> RefreshPairedDevicesAsync(
        HashSet<Guid> knownAudioContainers,
        CancellationToken ct = default)
    {
        _knownAudioContainers = knownAudioContainers;

        var collection = await DeviceInformation.FindAllAsync(
            PairedOnlyAqs,
            RequestedProperties,
            DeviceInformationKind.AssociationEndpoint).AsTask(ct).ConfigureAwait(false);

        foreach (var item in collection)
        {
            _rawById[item.Id] = item;
        }

        // Remove stale entries that are no longer paired when not actively scanning
        if (!IsScanning)
        {
            var currentIds = new HashSet<string>(collection.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var key in _rawById.Keys.ToList())
            {
                if (!currentIds.Contains(key))
                    _rawById.TryRemove(key, out _);
            }
        }

        var snapshot = BuildMergedDeviceList();
        DevicesUpdated?.Invoke(snapshot);
        return snapshot;
    }

    public void StartScan(HashSet<Guid> knownAudioContainers, TimeSpan? duration = null)
    {
        _knownAudioContainers = knownAudioContainers;
        StopScan();

        lock (_watcherLock)
        {
            if (_disposed)
                return;

            var watcher = DeviceInformation.CreateWatcher(
                BothProtocolsAqs,
                RequestedProperties,
                DeviceInformationKind.AssociationEndpoint);

            watcher.Added += OnWatcherAdded;
            watcher.Updated += OnWatcherUpdated;
            watcher.Removed += OnWatcherRemoved;
            watcher.EnumerationCompleted += OnWatcherEnumerationCompleted;
            watcher.Stopped += OnWatcherStopped;

            _scanWatcher = watcher;
            IsScanning = true;
            ScanningStateChanged?.Invoke(true);
            LogMessage?.Invoke(LogLevel.Info, "Scanning for Classic & LE Bluetooth devices...");

            watcher.Start();

            var timeout = duration ?? TimeSpan.FromSeconds(25);
            _scanTimeoutCts = new CancellationTokenSource();
            var ct = _scanTimeoutCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(timeout, ct).ConfigureAwait(false);
                    StopScan();
                }
                catch (OperationCanceledException)
                {
                }
            }, ct);
        }
    }

    public void StopScan()
    {
        DeviceWatcher? watcherToStop;
        lock (_watcherLock)
        {
            _scanTimeoutCts?.Cancel();
            _scanTimeoutCts?.Dispose();
            _scanTimeoutCts = null;

            watcherToStop = _scanWatcher;
            _scanWatcher = null;
        }

        if (watcherToStop is not null)
        {
            try
            {
                if (watcherToStop.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    watcherToStop.Stop();
            }
            catch
            {
            }

            watcherToStop.Added -= OnWatcherAdded;
            watcherToStop.Updated -= OnWatcherUpdated;
            watcherToStop.Removed -= OnWatcherRemoved;
            watcherToStop.EnumerationCompleted -= OnWatcherEnumerationCompleted;
            watcherToStop.Stopped -= OnWatcherStopped;
        }

        if (IsScanning)
        {
            IsScanning = false;
            ScanningStateChanged?.Invoke(false);
            LogMessage?.Invoke(LogLevel.Info, "Bluetooth scan finished.");
        }
    }

    public IReadOnlyList<BluetoothDeviceInfo> GetCurrentSnapshot() => BuildMergedDeviceList();

    public async Task<(bool Success, string Message, BluetoothDeviceInfo? UpdatedDevice)> PairDeviceAsync(
        BluetoothDeviceInfo target,
        Func<string, CancellationToken, Task<string?>> requestPinAsync,
        CancellationToken ct)
    {
        DeviceInformation? devInfo = await ResolveDeviceInformationAsync(target, ct).ConfigureAwait(false);
        if (devInfo is null)
            return (false, $"Device {target.Name} is no longer visible to Windows.", null);

        if (devInfo.Pairing.IsPaired)
        {
            var refreshed = await RefreshSingleDeviceAsync(devInfo.Id, target, ct).ConfigureAwait(false);
            return (true, "Already paired.", refreshed);
        }

        if (!devInfo.Pairing.CanPair)
            return (false, "Device is not currently accepting pairing (ensure pairing mode is active).", null);

        var customPairing = devInfo.Pairing.Custom;

        async void OnPairingRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                switch (args.PairingKind)
                {
                    case DevicePairingKinds.ConfirmOnly:
                    case DevicePairingKinds.ConfirmPinMatch:
                        // Safe: only registered inside an explicit user-triggered pair/re-pair of this exact target.
                        args.Accept();
                        break;

                    case DevicePairingKinds.ProvidePin:
                        string? pin = await requestPinAsync(target.Name, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(pin))
                            args.Accept(pin);
                        break;
                }
            }
            catch
            {
                // Leave unaccepted on cancellation/error.
            }
            finally
            {
                deferral.Complete();
            }
        }

        customPairing.PairingRequested += OnPairingRequested;
        try
        {
            var kinds =
                DevicePairingKinds.ConfirmOnly |
                DevicePairingKinds.ConfirmPinMatch |
                DevicePairingKinds.ProvidePin;

            var result = await customPairing.PairAsync(kinds, DevicePairingProtectionLevel.Default)
                .AsTask(ct)
                .ConfigureAwait(false);

            bool ok = result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired;
            if (!ok)
                return (false, $"Pairing failed: {result.Status}", null);

            // Allow Windows PnP a brief moment to update ContainerId & pairing flags.
            await Task.Delay(500, ct).ConfigureAwait(false);
            var updated = await RefreshSingleDeviceAsync(devInfo.Id, target, ct).ConfigureAwait(false);
            return (true, "Paired successfully.", updated);
        }
        finally
        {
            customPairing.PairingRequested -= OnPairingRequested;
        }
    }

    public async Task<(bool Success, string Message)> UnpairDeviceAsync(
        BluetoothDeviceInfo target,
        CancellationToken ct)
    {
        var allPaired = await DeviceInformation.FindAllAsync(
            PairedOnlyAqs,
            RequestedProperties,
            DeviceInformationKind.AssociationEndpoint).AsTask(ct).ConfigureAwait(false);

        var matching = new List<DeviceInformation>();
        string normalizedMac = BluetoothDeviceInfo.NormalizeMacAddress(target.MacAddress);

        foreach (var item in allPaired)
        {
            string itemMac = ReadMacAddress(item);
            Guid itemContainer = ReadContainerId(item);

            bool sameId = target.AllDeviceIds().Any(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase));
            bool sameMac = !string.IsNullOrEmpty(normalizedMac) &&
                           string.Equals(itemMac, normalizedMac, StringComparison.OrdinalIgnoreCase);
            bool sameContainer = target.ContainerId != Guid.Empty && itemContainer == target.ContainerId;

            if (sameId || sameMac || sameContainer)
                matching.Add(item);
        }

        if (matching.Count == 0)
            return (true, "No paired Windows entries found to remove.");

        var errors = new List<string>();
        foreach (var entry in matching)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (entry.Pairing.IsPaired)
                {
                    var res = await entry.Pairing.UnpairAsync().AsTask(ct).ConfigureAwait(false);
                    if (res.Status is not (DeviceUnpairingResultStatus.Unpaired or DeviceUnpairingResultStatus.AlreadyUnpaired))
                        errors.Add($"{entry.Name}: {res.Status}");
                    else
                        _rawById.TryRemove(entry.Id, out _);
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }
        }

        return errors.Count == 0
            ? (true, $"Unpaired {matching.Count} Bluetooth record(s).")
            : (false, string.Join("; ", errors));
    }

    /// <summary>
    /// Security-hardened advertising probe: strictly matches by normalized Bluetooth MAC address
    /// (never by spoofable device name) to determine whether the exact target is advertising in pairing mode.
    /// </summary>
    public async Task<BluetoothDeviceInfo?> FindAdvertisingDeviceByMacAsync(
        string macAddress,
        TimeSpan timeout,
        CancellationToken ct)
    {
        string normalizedMac = BluetoothDeviceInfo.NormalizeMacAddress(macAddress);
        if (string.IsNullOrEmpty(normalizedMac))
            return null;

        var tcs = new TaskCompletionSource<BluetoothDeviceInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = DeviceInformation.CreateWatcher(
            BothProtocolsAqs,
            RequestedProperties,
            DeviceInformationKind.AssociationEndpoint);

        void Evaluate(DeviceInformation info)
        {
            string mac = ReadMacAddress(info);
            if (!string.Equals(mac, normalizedMac, StringComparison.OrdinalIgnoreCase))
                return;

            bool canPair = info.Pairing.CanPair;
            bool isPresent = ReadBool(info, "System.Devices.Aep.IsPresent");
            bool isConnectable = ReadBool(info, "System.Devices.Aep.Bluetooth.Le.IsConnectable");

            if (canPair && (isPresent || isConnectable || !info.Pairing.IsPaired))
            {
                _rawById[info.Id] = info;
                var merged = BuildMergedDeviceList().FirstOrDefault(d =>
                    string.Equals(d.MacAddress, normalizedMac, StringComparison.OrdinalIgnoreCase));
                tcs.TrySetResult(merged);
            }
        }

        void OnAdded(DeviceWatcher _, DeviceInformation info) => Evaluate(info);
        void OnUpdated(DeviceWatcher _, DeviceInformationUpdate update)
        {
            if (_rawById.TryGetValue(update.Id, out var existing))
            {
                existing.Update(update);
                Evaluate(existing);
            }
        }

        watcher.Added += OnAdded;
        watcher.Updated += OnUpdated;

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        try
        {
            watcher.Start();
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct)).ConfigureAwait(false);
            if (completed == tcs.Task)
                return await tcs.Task.ConfigureAwait(false);
            return null;
        }
        finally
        {
            try
            {
                if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    watcher.Stop();
            }
            catch
            {
            }
            watcher.Added -= OnAdded;
            watcher.Updated -= OnUpdated;
        }
    }

    /// <summary>
    /// Attempts a WinRT-level link wake (RFCOMM uncached service query for Classic,
    /// GATT uncached query for LE) as a complement/fallback to KSPROPERTY_ONESHOT_RECONNECT.
    /// </summary>
    public async Task<bool> TryWakeBluetoothLinkAsync(BluetoothDeviceInfo target, CancellationToken ct)
    {
        bool anyConnected = false;

        foreach (string id in target.AllDeviceIds())
        {
            ct.ThrowIfCancellationRequested();

            if (id.Contains("Bluetooth#Bluetooth", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var bt = await BluetoothDevice.FromIdAsync(id).AsTask(ct).ConfigureAwait(false);
                    if (bt is not null)
                    {
                        var services = await bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached)
                            .AsTask(ct).ConfigureAwait(false);
                        if (bt.ConnectionStatus == BluetoothConnectionStatus.Connected || services.Services.Count > 0)
                            anyConnected = true;
                    }
                }
                catch
                {
                }
            }
            else if (id.Contains("BluetoothLE#BluetoothLE", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var ble = await BluetoothLEDevice.FromIdAsync(id).AsTask(ct).ConfigureAwait(false);
                    if (ble is not null)
                    {
                        var gatt = await ble.GetGattServicesAsync(BluetoothCacheMode.Uncached)
                            .AsTask(ct).ConfigureAwait(false);
                        if (ble.ConnectionStatus == BluetoothConnectionStatus.Connected || gatt.Services.Count > 0)
                            anyConnected = true;
                    }
                }
                catch
                {
                }
            }
        }

        return anyConnected;
    }

    public async Task<bool> IsBluetoothRadioConnectedAsync(BluetoothDeviceInfo target, CancellationToken ct)
    {
        foreach (string id in target.AllDeviceIds())
        {
            try
            {
                if (id.Contains("Bluetooth#Bluetooth", StringComparison.OrdinalIgnoreCase))
                {
                    using var bt = await BluetoothDevice.FromIdAsync(id).AsTask(ct).ConfigureAwait(false);
                    if (bt?.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        return true;
                }
                else if (id.Contains("BluetoothLE#BluetoothLE", StringComparison.OrdinalIgnoreCase))
                {
                    using var ble = await BluetoothLEDevice.FromIdAsync(id).AsTask(ct).ConfigureAwait(false);
                    if (ble?.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    private async Task<DeviceInformation?> ResolveDeviceInformationAsync(BluetoothDeviceInfo target, CancellationToken ct)
    {
        if (_rawById.TryGetValue(target.DeviceId, out var cached))
            return cached;

        try
        {
            var direct = await DeviceInformation.CreateFromIdAsync(
                target.DeviceId,
                RequestedProperties,
                DeviceInformationKind.AssociationEndpoint).AsTask(ct).ConfigureAwait(false);
            if (direct is not null)
            {
                _rawById[direct.Id] = direct;
                return direct;
            }
        }
        catch
        {
        }

        return null;
    }

    private async Task<BluetoothDeviceInfo> RefreshSingleDeviceAsync(
        string deviceId,
        BluetoothDeviceInfo fallback,
        CancellationToken ct)
    {
        try
        {
            var fresh = await DeviceInformation.CreateFromIdAsync(
                deviceId,
                RequestedProperties,
                DeviceInformationKind.AssociationEndpoint).AsTask(ct).ConfigureAwait(false);
            if (fresh is not null)
                _rawById[fresh.Id] = fresh;
        }
        catch
        {
        }

        var snapshot = BuildMergedDeviceList();
        DevicesUpdated?.Invoke(snapshot);

        return snapshot.FirstOrDefault(d =>
                   string.Equals(d.MacAddress, fallback.MacAddress, StringComparison.OrdinalIgnoreCase))
               ?? fallback;
    }

    private void OnWatcherAdded(DeviceWatcher sender, DeviceInformation args)
    {
        _rawById[args.Id] = args;
        DevicesUpdated?.Invoke(BuildMergedDeviceList());
    }

    private void OnWatcherUpdated(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        if (_rawById.TryGetValue(args.Id, out var existing))
        {
            existing.Update(args);
            DevicesUpdated?.Invoke(BuildMergedDeviceList());
        }
    }

    private void OnWatcherRemoved(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        if (_rawById.TryRemove(args.Id, out _))
            DevicesUpdated?.Invoke(BuildMergedDeviceList());
    }

    private void OnWatcherEnumerationCompleted(DeviceWatcher sender, object args)
    {
        DevicesUpdated?.Invoke(BuildMergedDeviceList());
    }

    private void OnWatcherStopped(DeviceWatcher sender, object args)
    {
        if (IsScanning)
        {
            IsScanning = false;
            ScanningStateChanged?.Invoke(false);
        }
    }

    private IReadOnlyList<BluetoothDeviceInfo> BuildMergedDeviceList()
    {
        var mergedByKey = new Dictionary<string, BluetoothDeviceInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in _rawById.Values)
        {
            string mac = ReadMacAddress(raw);
            Guid containerId = ReadContainerId(raw);
            string protocol = ReadString(raw, "System.Devices.Aep.ProtocolId");
            bool isClassic = string.Equals(protocol, ClassicProtocolGuid, StringComparison.OrdinalIgnoreCase);
            bool isLe = string.Equals(protocol, LeProtocolGuid, StringComparison.OrdinalIgnoreCase);
            bool isPaired = raw.Pairing.IsPaired;
            bool canPair = raw.Pairing.CanPair;
            bool isConnected = ReadBool(raw, "System.Devices.Aep.IsConnected");
            bool isPresent = ReadBool(raw, "System.Devices.Aep.IsPresent");
            bool isConnectable = ReadBool(raw, "System.Devices.Aep.Bluetooth.Le.IsConnectable");
            string category = ReadString(raw, "System.Devices.Aep.Category");
            int? rssi = ReadInt(raw, "System.Devices.Aep.SignalStrength");

            // Skip completely unnamed BLE beacons unless paired.
            if (!isPaired && string.IsNullOrWhiteSpace(raw.Name))
                continue;

            string safeName = BluetoothDeviceInfo.SanitizeDisplayName(raw.Name, mac);
            string key = !string.IsNullOrEmpty(mac)
                ? $"MAC:{mac}"
                : containerId != Guid.Empty
                    ? $"CID:{containerId:N}"
                    : $"ID:{raw.Id}";

            bool isAudio = DetermineAudioCapability(safeName, category, containerId);
            bool isAdvertising = !isPaired && canPair && (isPresent || isConnectable || rssi.HasValue);

            if (mergedByKey.TryGetValue(key, out var existing))
            {
                // Prefer Classic AEP as primary DeviceId when merging dual-mode devices.
                if (isClassic && !existing.IsClassic)
                {
                    var promoted = new BluetoothDeviceInfo
                    {
                        DeviceId = raw.Id,
                        SecondaryDeviceId = existing.DeviceId,
                        MacAddress = existing.MacAddress,
                        ContainerId = containerId != Guid.Empty ? containerId : existing.ContainerId,
                        Name = !string.IsNullOrWhiteSpace(raw.Name) ? safeName : existing.Name,
                        IsPaired = existing.IsPaired || isPaired,
                        CanPair = existing.CanPair || canPair,
                        IsConnected = existing.IsConnected || isConnected,
                        IsPresent = existing.IsPresent || isPresent,
                        IsAdvertising = existing.IsAdvertising || isAdvertising,
                        IsAudioCapable = existing.IsAudioCapable || isAudio,
                        IsClassic = true,
                        IsLe = existing.IsLe || isLe,
                        SignalStrength = rssi ?? existing.SignalStrength,
                        Category = !string.IsNullOrWhiteSpace(category) ? category : existing.Category
                    };
                    mergedByKey[key] = promoted;
                }
                else
                {
                    existing.SecondaryDeviceId ??= raw.Id;
                    if (existing.ContainerId == Guid.Empty && containerId != Guid.Empty)
                        existing.ContainerId = containerId;
                    existing.IsPaired |= isPaired;
                    existing.CanPair |= canPair;
                    existing.IsConnected |= isConnected;
                    existing.IsPresent |= isPresent;
                    existing.IsAdvertising |= isAdvertising;
                    existing.IsAudioCapable |= isAudio;
                    existing.IsClassic |= isClassic;
                    existing.IsLe |= isLe;
                    existing.SignalStrength ??= rssi;
                    if (string.IsNullOrWhiteSpace(existing.Category))
                        existing.Category = category;
                }
            }
            else
            {
                mergedByKey[key] = new BluetoothDeviceInfo
                {
                    DeviceId = raw.Id,
                    MacAddress = mac,
                    ContainerId = containerId,
                    Name = safeName,
                    IsPaired = isPaired,
                    CanPair = canPair,
                    IsConnected = isConnected,
                    IsPresent = isPresent,
                    IsAdvertising = isAdvertising,
                    IsAudioCapable = isAudio,
                    IsClassic = isClassic,
                    IsLe = isLe,
                    SignalStrength = rssi,
                    Category = category
                };
            }
        }

        return mergedByKey.Values.ToList();
    }

    private bool DetermineAudioCapability(string name, string category, Guid containerId)
    {
        if (containerId != Guid.Empty && _knownAudioContainers.Contains(containerId))
            return true;

        if (!string.IsNullOrWhiteSpace(category) &&
            AudioCategoryKeywords.Any(k => category.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (AudioNameHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    private static string ReadMacAddress(DeviceInformation info)
    {
        string raw = ReadString(info, "System.Devices.Aep.DeviceAddress");
        return BluetoothDeviceInfo.NormalizeMacAddress(raw);
    }

    private static Guid ReadContainerId(DeviceInformation info)
    {
        if (info.Properties.TryGetValue("System.Devices.ContainerId", out object? val))
        {
            if (val is Guid g) return g;
            if (val is string s && Guid.TryParse(s, out var parsed)) return parsed;
        }
        return Guid.Empty;
    }

    private static string ReadString(DeviceInformation info, string propName)
    {
        if (!info.Properties.TryGetValue(propName, out object? val) || val is null)
            return string.Empty;

        if (val is string s)
            return s;

        if (val is IEnumerable<string> arr)
            return string.Join(", ", arr);

        return val.ToString() ?? string.Empty;
    }

    private static bool ReadBool(DeviceInformation info, string propName)
    {
        return info.Properties.TryGetValue(propName, out object? val) && val is bool b && b;
    }

    private static int? ReadInt(DeviceInformation info, string propName)
    {
        if (!info.Properties.TryGetValue(propName, out object? val) || val is null)
            return null;

        return val switch
        {
            int i => i,
            short s => s,
            sbyte sb => sb,
            _ => null
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopScan();
    }
}
