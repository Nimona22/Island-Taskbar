using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Narrow power-action boundary; native code lives only in the adapter implementation.</summary>
    internal interface IPowerActionService
    {
        Task<bool> ExecuteAsync(SystemPowerAction action, CancellationToken cancellationToken);
    }
}
