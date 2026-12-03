using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Interfaces;

/// <summary>ARCHITECTURE §5: only this adapter reads or changes taskbar window state.</summary>
internal interface ITaskbarVisibilityController
{
    TaskbarVisibilityState Capture();
    void Protect(TaskbarVisibilityState state);
    TaskbarLifecycleResult ReleaseProtection(TaskbarVisibilityState state);
    void SetVisible(TaskbarVisibilityState state, TaskbarWindowState window, bool visible);
    bool AreHidden(TaskbarVisibilityState state);
    bool HasWindowSetChanged(TaskbarVisibilityState state);
    TaskbarLifecycleResult Restore(TaskbarVisibilityState state, bool releaseOwnership);
}
