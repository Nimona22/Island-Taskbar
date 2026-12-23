namespace IslandTaskbar.Models
{
    internal sealed record InstalledAppCandidate(string DisplayName, string ShortcutPath,
        LaunchReference LaunchReference, ApplicationIcon? Icon);
}
