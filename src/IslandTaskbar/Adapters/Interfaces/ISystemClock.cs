using System;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces
{
    internal interface ISystemClock
    {
        ClockSnapshot Read(DateTimeOffset utcNow);
    }
}
