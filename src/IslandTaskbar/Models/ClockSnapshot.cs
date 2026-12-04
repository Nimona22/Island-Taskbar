namespace IslandTaskbar.Models
{
    internal sealed record ClockSnapshot(string TimeText, string DateText, string AccessibleName, bool ShowsSeconds = false);
}
