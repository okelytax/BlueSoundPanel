using BlueSoundPanel.Models;
using BlueSoundPanel.Services;
using Xunit;

namespace BlueSoundPanel.Tests;

public sealed class EndpointMatcherTests
{
    [Fact]
    public void SelectBestActiveEndpoint_PrefersStereoOverHandsFree_ForSameContainerId()
    {
        var containerId = Guid.NewGuid();
        var device = new BluetoothDeviceInfo
        {
            DeviceId = "Bluetooth#Bluetooth00:11:22:33:44:55-aa:bb:cc:dd:ee:01",
            MacAddress = "AA:BB:CC:DD:EE:01",
            ContainerId = containerId,
            Name = "Studio Buds",
            IsPaired = true
        };

        var endpoints = new List<AudioEndpointInfo>
        {
            MakeEndpoint("ep-hfp", "Headset (Studio Buds Hands-Free AG Audio)", "Studio Buds Hands-Free", containerId, AudioEndpointState.Active),
            MakeEndpoint("ep-stereo", "Headphones (Studio Buds Stereo)", "Studio Buds Stereo", containerId, AudioEndpointState.Active),
            MakeEndpoint("ep-speakers", "Speakers (Integrated Audio)", "Integrated Audio", Guid.NewGuid(), AudioEndpointState.Active, isBluetooth: false)
        };

        var best = EndpointMatcher.SelectBestActiveEndpoint(device, endpoints);

        Assert.NotNull(best);
        Assert.Equal("ep-stereo", best!.EndpointId);
        Assert.False(best.IsHandsFree);
    }

    [Fact]
    public void SelectBestActiveEndpoint_IgnoresDuplicateStaleUnpluggedEndpoints()
    {
        var containerId = Guid.NewGuid();
        var device = new BluetoothDeviceInfo
        {
            DeviceId = "Bluetooth#id-2",
            MacAddress = "AA:BB:CC:DD:EE:02",
            ContainerId = containerId,
            Name = "Travel Speaker",
            IsPaired = true
        };

        var endpoints = new List<AudioEndpointInfo>
        {
            MakeEndpoint("ep-stale-1", "Speakers (Travel Speaker)", "Travel Speaker", containerId, AudioEndpointState.NotPresent),
            MakeEndpoint("ep-stale-2", "Speakers (Travel Speaker)", "Travel Speaker", containerId, AudioEndpointState.Unplugged),
            MakeEndpoint("ep-live", "Speakers (Travel Speaker)", "Travel Speaker", containerId, AudioEndpointState.Active)
        };

        var best = EndpointMatcher.SelectBestActiveEndpoint(device, endpoints);

        Assert.NotNull(best);
        Assert.Equal("ep-live", best!.EndpointId);
    }

    [Fact]
    public void SelectBestActiveEndpoint_FallsBackToDeviceName_WhenContainerIdChangesAfterRepair()
    {
        var oldContainerId = Guid.NewGuid();
        var newContainerId = Guid.NewGuid();
        var device = new BluetoothDeviceInfo
        {
            DeviceId = "Bluetooth#id-3",
            MacAddress = "AA:BB:CC:DD:EE:03",
            ContainerId = oldContainerId,
            Name = "OpenRun Pro",
            IsPaired = true
        };

        var endpoints = new List<AudioEndpointInfo>
        {
            MakeEndpoint("ep-other", "Speakers (Desktop DAC)", "Desktop DAC", Guid.NewGuid(), AudioEndpointState.Active, isBluetooth: false),
            MakeEndpoint("ep-hfp", "Headset (OpenRun Pro Hands-Free)", "OpenRun Pro Hands-Free", newContainerId, AudioEndpointState.Active),
            MakeEndpoint("ep-a2dp", "Headphones (OpenRun Pro)", "OpenRun Pro", newContainerId, AudioEndpointState.Active)
        };

        var best = EndpointMatcher.SelectBestActiveEndpoint(device, endpoints);

        Assert.NotNull(best);
        Assert.Equal("ep-a2dp", best!.EndpointId);
    }

    [Fact]
    public void FindKsTargetEndpoints_IncludesUnpluggedButExcludesNotPresent_OrderedStereoFirst()
    {
        var containerId = Guid.NewGuid();
        var device = new BluetoothDeviceInfo
        {
            DeviceId = "Bluetooth#id-4",
            MacAddress = "AA:BB:CC:DD:EE:04",
            ContainerId = containerId,
            Name = "Studio Over-Ear",
            IsPaired = true
        };

        var endpoints = new List<AudioEndpointInfo>
        {
            MakeEndpoint("ep-ghost", "Headphones (Studio Over-Ear)", "Studio Over-Ear", containerId, AudioEndpointState.NotPresent),
            MakeEndpoint("ep-hfp", "Headset (Studio Over-Ear Hands-Free AG Audio)", "Studio Over-Ear Hands-Free", containerId, AudioEndpointState.Unplugged),
            MakeEndpoint("ep-stereo", "Headphones (Studio Over-Ear Stereo)", "Studio Over-Ear Stereo", containerId, AudioEndpointState.Unplugged)
        };

        var targets = EndpointMatcher.FindKsTargetEndpoints(device, endpoints);

        Assert.Equal(2, targets.Count);
        Assert.Equal("ep-stereo", targets[0].EndpointId);
        Assert.Equal("ep-hfp", targets[1].EndpointId);
    }

    private static AudioEndpointInfo MakeEndpoint(
        string id,
        string friendlyName,
        string description,
        Guid containerId,
        AudioEndpointState state,
        bool isBluetooth = true)
    {
        int score = EndpointMatcher.ComputeStereoPreferenceScore(friendlyName, description, out bool isHfp);
        return new AudioEndpointInfo(
            EndpointId: id,
            FriendlyName: friendlyName,
            DeviceDescription: description,
            ContainerId: containerId,
            State: state,
            IsDefaultMultimedia: false,
            IsDefaultCommunications: false,
            IsBluetooth: isBluetooth,
            IsHandsFree: isHfp,
            StereoPreferenceScore: score);
    }
}
