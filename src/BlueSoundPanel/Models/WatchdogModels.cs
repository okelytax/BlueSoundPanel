namespace BlueSoundPanel.Models;

public enum WatchdogPhase
{
    Idle,
    Pairing,
    Connecting,
    WaitingForEndpoint,
    SwitchingAudio,
    LockedConnected,
    Reconnecting,
    AutoRepairing,
    ForceRepairing,
    Disconnecting
}

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record WatchdogStatus(
    WatchdogPhase Phase,
    BluetoothDeviceInfo? TargetDevice,
    int ConsecutiveFailures,
    string Message,
    string? ActiveEndpointName,
    string? PreviousOutputEndpointId)
{
    public bool IsActive => Phase != WatchdogPhase.Idle;

    public static WatchdogStatus IdleStatus { get; } = new(
        WatchdogPhase.Idle,
        null,
        0,
        "Idle",
        null,
        null);
}

public sealed record LogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Message)
{
    public string FormattedTime => Timestamp.ToLocalTime().ToString("HH:mm:ss");
}
