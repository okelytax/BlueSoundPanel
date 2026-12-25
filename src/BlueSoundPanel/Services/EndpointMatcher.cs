using BlueSoundPanel.Models;

namespace BlueSoundPanel.Services;

/// <summary>
/// Pure matching and ranking logic that maps a physical Bluetooth device
/// to its optimal Windows Core Audio WASAPI playback endpoint (preferring A2DP Stereo
/// over Hands-Free HFP and ignoring stale/ghost endpoints).
/// </summary>
public static class EndpointMatcher
{
    public static int ComputeStereoPreferenceScore(
        string friendlyName,
        string deviceDescription,
        out bool isHandsFree)
    {
        string combined = $"{friendlyName} {deviceDescription}".ToLowerInvariant();

        isHandsFree =
            combined.Contains("hands-free") ||
            combined.Contains("hands free") ||
            combined.Contains("ag audio") ||
            combined.Contains("hfp");

        if (isHandsFree)
            return -100;

        int score = 0;
        if (combined.Contains("stereo") || combined.Contains("a2dp"))
            score += 100;
        if (combined.Contains("le audio"))
            score += 70;
        if (combined.Contains("headphones") || combined.Contains("earbuds") || combined.Contains("speakers"))
            score += 50;
        else if (combined.Contains("headset"))
            score += 10;

        return score;
    }

    public static AudioEndpointInfo? SelectBestActiveEndpoint(
        BluetoothDeviceInfo target,
        IReadOnlyList<AudioEndpointInfo> endpoints)
    {
        if (endpoints.Count == 0)
            return null;

        var active = endpoints
            .Where(e => e.State == AudioEndpointState.Active)
            .ToList();

        if (active.Count == 0)
            return null;

        var matched = MatchCandidates(target, active);
        if (matched.Count == 0)
            return null;

        return matched
            .OrderBy(e => e.IsHandsFree ? 1 : 0)
            .ThenByDescending(e => e.StereoPreferenceScore)
            .ThenByDescending(e => e.IsDefaultMultimedia ? 1 : 0)
            .ThenBy(e => e.EndpointId, StringComparer.Ordinal)
            .First();
    }

    /// <summary>
    /// Returns matching Bluetooth audio endpoints (Active or Unplugged) ordered so A2DP Stereo
    /// filters are signaled first when issuing KSPROPERTY_ONESHOT_RECONNECT / DISCONNECT.
    /// </summary>
    public static IReadOnlyList<AudioEndpointInfo> FindKsTargetEndpoints(
        BluetoothDeviceInfo target,
        IReadOnlyList<AudioEndpointInfo> allEndpoints)
    {
        var eligible = allEndpoints
            .Where(e => e.State is AudioEndpointState.Active or AudioEndpointState.Unplugged)
            .ToList();

        var matched = MatchCandidates(target, eligible);
        return matched
            .OrderBy(e => e.IsHandsFree ? 1 : 0)
            .ThenByDescending(e => e.State == AudioEndpointState.Active ? 1 : 0)
            .ThenByDescending(e => e.StereoPreferenceScore)
            .ThenBy(e => e.EndpointId, StringComparer.Ordinal)
            .ToList();
    }

    private static List<AudioEndpointInfo> MatchCandidates(
        BluetoothDeviceInfo target,
        List<AudioEndpointInfo> candidates)
    {
        // Priority 1: Exact Windows PnP ContainerId match (survives endpoint renames)
        if (target.ContainerId != Guid.Empty)
        {
            var byContainer = candidates
                .Where(e => e.ContainerId == target.ContainerId)
                .ToList();
            if (byContainer.Count > 0)
                return byContainer;
        }

        // Priority 2: Fallback normalized device name match (handles fresh ContainerId after re-pair)
        string normalizedTarget = NormalizeForComparison(target.Name);
        if (normalizedTarget.Length < 3)
            return new List<AudioEndpointInfo>();

        var exactParenthesized = candidates
            .Where(e => ContainsParenthesizedName(e.FriendlyName, normalizedTarget))
            .ToList();
        if (exactParenthesized.Count > 0)
            return exactParenthesized;

        return candidates
            .Where(e =>
                NormalizeForComparison(e.FriendlyName).Contains(normalizedTarget, StringComparison.Ordinal) ||
                NormalizeForComparison(e.DeviceDescription).Contains(normalizedTarget, StringComparison.Ordinal))
            .ToList();
    }

    private static bool ContainsParenthesizedName(string friendlyName, string normalizedTarget)
    {
        int open = friendlyName.IndexOf('(');
        int close = friendlyName.LastIndexOf(')');
        if (open < 0 || close <= open + 1)
            return false;

        string inside = NormalizeForComparison(friendlyName.Substring(open + 1, close - open - 1));
        return string.Equals(inside, normalizedTarget, StringComparison.Ordinal) ||
               inside.StartsWith(normalizedTarget + " ", StringComparison.Ordinal) ||
               inside.Contains(normalizedTarget, StringComparison.Ordinal);
    }

    private static string NormalizeForComparison(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var chars = text
            .ToLowerInvariant()
            .Where(c => char.IsLetterOrDigit(c) || c == ' ')
            .ToArray();

        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
