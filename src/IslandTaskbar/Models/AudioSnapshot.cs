namespace IslandTaskbar.Models
{
    internal sealed record AudioSnapshot(bool IsAvailable, float VolumeScalar, bool IsMuted)
    {
        public static AudioSnapshot Unavailable { get; } = new(false, 0f, false);
    }
}
