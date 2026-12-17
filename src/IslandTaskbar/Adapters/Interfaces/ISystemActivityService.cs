using System;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    internal interface ISystemActivityService : IDisposable
    {
        void BeginSession();
        void EndSession();
        SystemActivitySample ReadSample();
    }
}
