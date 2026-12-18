namespace IslandTaskbar.Adapters.Interfaces
{
    /// <summary>Probes pointer button and client-area cursor state without exposing Win32 to Presentation.</summary>
    internal interface IPointerInputProbe
    {
        bool IsAnyMouseButtonDown();
        bool TryGetClientCursorPosition(nint windowHandle, out int clientX, out int clientY);
    }
}
