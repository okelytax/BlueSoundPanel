using BlueSoundPanel.Models;
using BlueSoundPanel.Services;
using Xunit;

namespace BlueSoundPanel.Tests;

public sealed class WatchdogStateMachineTests
{
    [Fact]
    public void HappyPath_UnpairedToLockedConnected_TransitionsCleanly()
    {
        var phase = WatchdogPhase.Idle;

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.StartUnpaired);
        Assert.Equal(WatchdogPhase.Pairing, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.PairSucceeded);
        Assert.Equal(WatchdogPhase.Connecting, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.LinkInitiated);
        Assert.Equal(WatchdogPhase.WaitingForEndpoint, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.EndpointReady);
        Assert.Equal(WatchdogPhase.SwitchingAudio, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.AudioSwitchVerified);
        Assert.Equal(WatchdogPhase.LockedConnected, phase);
    }

    [Fact]
    public void ConnectionDrop_EntersReconnecting_AndRetriesUntilDisconnect()
    {
        var phase = WatchdogStateMachine.NextPhase(WatchdogPhase.LockedConnected, WatchdogEvent.ConnectionDropped);
        Assert.Equal(WatchdogPhase.Reconnecting, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.BackoffElapsed);
        Assert.Equal(WatchdogPhase.Connecting, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.DisconnectRequested);
        Assert.Equal(WatchdogPhase.Disconnecting, phase);

        phase = WatchdogStateMachine.NextPhase(phase, WatchdogEvent.DisconnectCompleted);
        Assert.Equal(WatchdogPhase.Idle, phase);
    }

    [Fact]
    public void TieredAutoRepair_OnlyTriggersWhenFailuresMetAndAdvertisingAndCooldownElapsed()
    {
        var now = DateTimeOffset.UtcNow;

        // Below threshold -> false
        Assert.False(WatchdogStateMachine.ShouldTriggerAutoRepair(2, isTargetAdvertising: true, now, null));

        // Threshold met, but device NOT advertising (e.g., powered off) -> must NOT nuke bond
        Assert.False(WatchdogStateMachine.ShouldTriggerAutoRepair(3, isTargetAdvertising: false, now, null));

        // Threshold met AND advertising AND no prior auto-repair -> true
        Assert.True(WatchdogStateMachine.ShouldTriggerAutoRepair(3, isTargetAdvertising: true, now, null));

        // Inside cooldown window -> false
        Assert.False(WatchdogStateMachine.ShouldTriggerAutoRepair(4, isTargetAdvertising: true, now, now.AddSeconds(-10)));

        // After cooldown -> true
        Assert.True(WatchdogStateMachine.ShouldTriggerAutoRepair(4, isTargetAdvertising: true, now, now.AddSeconds(-35)));
    }

    [Fact]
    public void BackoffDelay_GrowsSmoothlyAndClampsAtEightSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), WatchdogStateMachine.ComputeBackoffDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(3), WatchdogStateMachine.ComputeBackoffDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(4.5), WatchdogStateMachine.ComputeBackoffDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(8), WatchdogStateMachine.ComputeBackoffDelay(10));
    }

    [Theory]
    [InlineData(WatchdogPhase.Pairing)]
    [InlineData(WatchdogPhase.Connecting)]
    [InlineData(WatchdogPhase.WaitingForEndpoint)]
    [InlineData(WatchdogPhase.SwitchingAudio)]
    [InlineData(WatchdogPhase.LockedConnected)]
    [InlineData(WatchdogPhase.Reconnecting)]
    [InlineData(WatchdogPhase.AutoRepairing)]
    [InlineData(WatchdogPhase.ForceRepairing)]
    public void DisconnectRequested_TransitionsEveryActivePhaseToDisconnecting(WatchdogPhase activePhase)
    {
        var next = WatchdogStateMachine.NextPhase(activePhase, WatchdogEvent.DisconnectRequested);
        Assert.Equal(WatchdogPhase.Disconnecting, next);
    }

    [Fact]
    public void SanitizeDisplayName_StripsControlCharsAndTruncates()
    {
        string dirty = "Studio\r\n\t\0Headphones " + new string('X', 80);
        string sanitized = BluetoothDeviceInfo.SanitizeDisplayName(dirty, "AA:BB:CC:DD:EE:01");

        Assert.DoesNotContain("\r", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", sanitized, StringComparison.Ordinal);
        Assert.True(sanitized.Length <= 67);
    }

    [Fact]
    public void NormalizeMacAddress_FormatsConsistently()
    {
        Assert.Equal("AA:BB:CC:DD:EE:FF", BluetoothDeviceInfo.NormalizeMacAddress("aa-bb-cc-dd-ee-ff"));
        Assert.Equal("AA:BB:CC:DD:EE:FF", BluetoothDeviceInfo.NormalizeMacAddress("aabbccddeeff"));
    }

    [Fact]
    public void TryFormatQuotedExecutableCommand_RejectsNonExeOrMissingFile()
    {
        Assert.False(SettingsAndStartupService.TryFormatQuotedExecutableCommand(@"C:\nonexistent\fake.exe", out _, out _));
        Assert.False(SettingsAndStartupService.TryFormatQuotedExecutableCommand(@"C:\Windows\System32\drivers\etc\hosts", out _, out _));
    }
}
