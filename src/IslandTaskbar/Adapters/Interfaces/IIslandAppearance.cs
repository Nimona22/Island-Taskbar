using System;

namespace IslandTaskbar.Adapters.Interfaces
{
    internal interface IIslandAppearance : IDisposable
    {
        void ApplyHighContrast();
        void ApplyNormal();
        void UseOpaqueFallback();
    }
}
