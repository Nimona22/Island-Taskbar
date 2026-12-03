namespace IslandTaskbar.Models
{
    internal enum ShellExperience { Start, Search }
    internal enum ShellExperienceStatus { Accepted, Busy, Denied, OutcomeUnknown }
    internal sealed record ShellExperienceResult(ShellExperienceStatus Status);
}
