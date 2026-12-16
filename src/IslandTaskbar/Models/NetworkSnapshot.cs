namespace IslandTaskbar.Models
{
    /// <summary>Physical transport reported by the active Windows internet connection profile.</summary>
    internal enum NetworkTransportKind
    {
        Unknown,
        Wifi,
        Ethernet,
        Cellular
    }

    /// <summary>Reachability level reported by Windows, independent of any transfer-rate metric.</summary>
    internal enum NetworkConnectivityKind
    {
        Disconnected,
        NoInternet,
        LimitedInternet,
        Internet
    }

    /// <summary>Immutable US-016 network status snapshot; never contains transfer-rate data.</summary>
    internal sealed record NetworkSnapshot(bool IsAvailable, NetworkTransportKind Transport,
        NetworkConnectivityKind Connectivity, int SignalBars, string? ProfileName)
    {
        public static NetworkSnapshot Unavailable { get; } =
            new(false, NetworkTransportKind.Unknown, NetworkConnectivityKind.Disconnected, 0, null);
    }
}
