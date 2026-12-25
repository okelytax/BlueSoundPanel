namespace BlueSoundPanel.Models;

public sealed class AppSettings
{
    public HashSet<string> FavoriteMacAddresses { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool AudioOnlyFilter { get; set; } = true;

    public string? LastTargetMacAddress { get; set; }
}
