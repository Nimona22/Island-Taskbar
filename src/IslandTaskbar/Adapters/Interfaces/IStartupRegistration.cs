namespace IslandTaskbar.Adapters.Interfaces;

/// <summary>Per-user sign-in startup boundary for the current unpackaged desktop application.</summary>
internal interface IStartupRegistration
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}
