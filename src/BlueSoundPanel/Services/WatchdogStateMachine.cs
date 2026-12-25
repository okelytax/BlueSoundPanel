using BlueSoundPanel.Models;

namespace BlueSoundPanel.Services;

public enum WatchdogEvent
{
    StartPaired,
    StartUnpaired,
    PairSucceeded,
    PairFailed,
    LinkInitiated,
    LinkFailed,
    EndpointReady,
    EndpointTimeout,
    AudioSwitchVerified,
    AudioSwitchFailed,
    ConnectionDropped,
    BackoffElapsed,
    AutoRepairTriggered,
    AutoRepairUnpaired,
    ForceRepairRequested,
    ForceRepairDiscovered,
    DisconnectRequested,
    DisconnectCompleted
}

/// <summary>
/// Pure deterministic state-machine and escalation policy for the Tiered Bluetooth Watchdog.
/// </summary>
public static class WatchdogStateMachine
{
    public const int AutoRepairFailureThreshold = 3;
    public static readonly TimeSpan AutoRepairCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(8);

    public static TimeSpan ComputeBackoffDelay(int consecutiveFailures)
    {
        if (consecutiveFailures <= 1)
            return MinBackoff;

        double seconds = MinBackoff.TotalSeconds * Math.Pow(1.5, consecutiveFailures - 1);
        double clamped = Math.Min(seconds, MaxBackoff.TotalSeconds);
        return TimeSpan.FromSeconds(clamped);
    }

    /// <summary>
    /// Tiered Auto Re-pair guard: only unpair &amp; re-pair after repeated failures AND
    /// when the exact target device is actively observed advertising (preventing accidental
    /// bond deletion when headphones are simply turned off or out of range).
    /// </summary>
    public static bool ShouldTriggerAutoRepair(
        int consecutiveFailures,
        bool isTargetAdvertising,
        DateTimeOffset now,
        DateTimeOffset? lastAutoRepairAt)
    {
        if (consecutiveFailures < AutoRepairFailureThreshold)
            return false;

        if (!isTargetAdvertising)
            return false;

        if (lastAutoRepairAt.HasValue && (now - lastAutoRepairAt.Value) < AutoRepairCooldown)
            return false;

        return true;
    }

    public static WatchdogPhase NextPhase(WatchdogPhase current, WatchdogEvent ev)
    {
        if (ev == WatchdogEvent.DisconnectRequested)
            return current == WatchdogPhase.Idle ? WatchdogPhase.Idle : WatchdogPhase.Disconnecting;

        if (ev == WatchdogEvent.ForceRepairRequested)
            return WatchdogPhase.ForceRepairing;

        return (current, ev) switch
        {
            (WatchdogPhase.Idle, WatchdogEvent.StartUnpaired) => WatchdogPhase.Pairing,
            (WatchdogPhase.Idle, WatchdogEvent.StartPaired) => WatchdogPhase.Connecting,

            (WatchdogPhase.Pairing, WatchdogEvent.PairSucceeded) => WatchdogPhase.Connecting,
            (WatchdogPhase.Pairing, WatchdogEvent.PairFailed) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.Connecting, WatchdogEvent.LinkInitiated) => WatchdogPhase.WaitingForEndpoint,
            (WatchdogPhase.Connecting, WatchdogEvent.LinkFailed) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.WaitingForEndpoint, WatchdogEvent.EndpointReady) => WatchdogPhase.SwitchingAudio,
            (WatchdogPhase.WaitingForEndpoint, WatchdogEvent.EndpointTimeout) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.SwitchingAudio, WatchdogEvent.AudioSwitchVerified) => WatchdogPhase.LockedConnected,
            (WatchdogPhase.SwitchingAudio, WatchdogEvent.AudioSwitchFailed) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.LockedConnected, WatchdogEvent.ConnectionDropped) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.Reconnecting, WatchdogEvent.BackoffElapsed) => WatchdogPhase.Connecting,
            (WatchdogPhase.Reconnecting, WatchdogEvent.StartUnpaired) => WatchdogPhase.Pairing,
            (WatchdogPhase.Reconnecting, WatchdogEvent.AutoRepairTriggered) => WatchdogPhase.AutoRepairing,

            (WatchdogPhase.AutoRepairing, WatchdogEvent.AutoRepairUnpaired) => WatchdogPhase.Pairing,
            (WatchdogPhase.AutoRepairing, WatchdogEvent.PairFailed) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.ForceRepairing, WatchdogEvent.ForceRepairDiscovered) => WatchdogPhase.Pairing,
            (WatchdogPhase.ForceRepairing, WatchdogEvent.PairFailed) => WatchdogPhase.Reconnecting,

            (WatchdogPhase.Disconnecting, WatchdogEvent.DisconnectCompleted) => WatchdogPhase.Idle,

            _ => current
        };
    }
}
