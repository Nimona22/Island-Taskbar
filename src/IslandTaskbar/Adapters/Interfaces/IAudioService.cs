using System;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Boundary for Windows Core Audio endpoint volume and mute state, independent of XAML.</summary>
    internal interface IAudioService : IDisposable
    {
        AudioSnapshot Current { get; }
        event EventHandler? Changed;
        void SetVolumeScalar(float scalar);
        void SetMute(bool muted);
        void ToggleMute();
    }
}
