namespace IslandTaskbar.Models
{
    internal enum ShellExperience { Start, Search, QuickSettings }
    internal enum ShellExperienceStatus { Accepted, Busy, Denied, OutcomeUnknown }
    internal sealed record ShellExperienceResult(ShellExperienceStatus Status);
}
