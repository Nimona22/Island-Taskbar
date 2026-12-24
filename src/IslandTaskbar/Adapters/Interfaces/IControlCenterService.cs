using System;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    internal interface IControlCenterService : IDisposable
    {
        ControlCenterSnapshot Current { get; }
        event EventHandler? Changed;
        Task RefreshAsync(CancellationToken cancellationToken);
        Task<RadioControlState> SetWifiAsync(bool enabled, CancellationToken cancellationToken);
        Task<RadioControlState> SetBluetoothAsync(bool enabled, CancellationToken cancellationToken);
        Task<BrightnessState> SetBrightnessAsync(int percent, CancellationToken cancellationToken);
        Task<bool> OpenSettingsAsync(ControlCenterTarget target, CancellationToken cancellationToken);
        Task<ShellExperienceResult> OpenQuickSettingsAsync(CancellationToken cancellationToken);
        Task<ShellExperienceResult> OpenCastAsync(CancellationToken cancellationToken);
        Task<ShellExperienceResult> OpenProjectAsync(CancellationToken cancellationToken);
    }
}
