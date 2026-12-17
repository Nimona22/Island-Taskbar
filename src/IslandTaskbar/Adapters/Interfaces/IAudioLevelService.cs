using System;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>
    /// Supplies normalized real-time system audio frequency band levels from loopback capture (US-023).
    /// </summary>
    internal interface IAudioLevelService : IDisposable
    {
        int BandCount { get; }
        bool IsAvailable { get; }
        bool IsActive { get; }
        event EventHandler? LevelsChanged;
        void CopyBands(Span<float> destination);
        void SetActive(bool active);
    }
}
