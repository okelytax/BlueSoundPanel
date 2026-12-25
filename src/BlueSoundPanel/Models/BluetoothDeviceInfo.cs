namespace BlueSoundPanel.Models;

public sealed class BluetoothDeviceInfo
{
    public required string DeviceId { get; init; }

    public string? SecondaryDeviceId { get; set; }

    public required string MacAddress { get; init; }

    public Guid ContainerId { get; set; }

    public required string Name { get; set; }

    public bool IsPaired { get; set; }

    public bool CanPair { get; set; }

    public bool IsConnected { get; set; }

    public bool IsPresent { get; set; }

    public bool IsAdvertising { get; set; }

    public bool IsAudioCapable { get; set; }

    public bool IsClassic { get; set; }

    public bool IsLe { get; set; }

    public bool IsFavorite { get; set; }

    public int? SignalStrength { get; set; }

    public string? Category { get; set; }

    public string ProtocolBadge => (IsClassic, IsLe) switch
    {
        (true, true) => "BT + LE",
        (true, false) => "Classic",
        (false, true) => "LE",
        _ => "BT"
    };

    public string StatusSummary
    {
        get
        {
            if (IsConnected) return "Connected";
            if (IsPaired) return "Paired";
            if (IsAdvertising || CanPair) return "Ready to pair";
            return "Nearby";
        }
    }

    public IEnumerable<string> AllDeviceIds()
    {
        if (!string.IsNullOrWhiteSpace(DeviceId))
            yield return DeviceId;
        if (!string.IsNullOrWhiteSpace(SecondaryDeviceId) &&
            !string.Equals(SecondaryDeviceId, DeviceId, StringComparison.OrdinalIgnoreCase))
            yield return SecondaryDeviceId;
    }

    public static string SanitizeDisplayName(string? rawName, string fallbackMac)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.IsNullOrWhiteSpace(fallbackMac) ? "Unknown Bluetooth Device" : $"Bluetooth ({fallbackMac})";

        // Strip ASCII/Unicode control characters to prevent UI/log spoofing.
        var cleaned = new string(rawName.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
            return string.IsNullOrWhiteSpace(fallbackMac) ? "Unknown Bluetooth Device" : $"Bluetooth ({fallbackMac})";

        const int maxLen = 64;
        return cleaned.Length > maxLen ? cleaned[..maxLen].TrimEnd() + "..." : cleaned;
    }

    public static string NormalizeMacAddress(string? rawAddress)
    {
        if (string.IsNullOrWhiteSpace(rawAddress))
            return string.Empty;

        var hexOnly = new string(rawAddress.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hexOnly.Length != 12)
            return rawAddress.Trim().ToUpperInvariant();

        return string.Join(":", Enumerable.Range(0, 6).Select(i => hexOnly.Substring(i * 2, 2)));
    }
}
