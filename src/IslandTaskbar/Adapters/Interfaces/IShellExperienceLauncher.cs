using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Requests the real Windows shell experience; acceptance does not confirm visibility.</summary>
    internal interface IShellExperienceLauncher
    {
        Task<ShellExperienceResult> OpenAsync(ShellExperience experience, CancellationToken cancellationToken);
    }
}
