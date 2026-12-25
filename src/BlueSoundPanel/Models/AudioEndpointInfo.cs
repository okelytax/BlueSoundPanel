namespace BlueSoundPanel.Models;

public enum AudioEndpointState
{
    Active,
    Disabled,
    NotPresent,
    Unplugged,
    Unknown
}

public sealed record AudioEndpointInfo(
    string EndpointId,
    string FriendlyName,
    string DeviceDescription,
    Guid ContainerId,
    AudioEndpointState State,
    bool IsDefaultMultimedia,
    bool IsDefaultCommunications,
    bool IsBluetooth,
    bool IsHandsFree,
    int StereoPreferenceScore)
{
    public bool IsDefaultAny => IsDefaultMultimedia || IsDefaultCommunications;

    public string RoleBadge => (IsDefaultMultimedia, IsDefaultCommunications) switch
    {
        (true, true) => "Default",
        (true, false) => "Media",
        (false, true) => "Comms",
        _ => string.Empty
    };
}
