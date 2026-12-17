namespace IslandTaskbar.Models
{
    /// <summary>Battery charge state reported by Windows power APIs (US-017).</summary>
    internal enum PowerChargeState
    {
        Unknown,
        Discharging,
        Charging,
        Full,
        Idle
    }

    /// <summary>Immutable US-017 battery and power supply snapshot.</summary>
    internal sealed record PowerStatusSnapshot(
        bool IsAvailable,
        bool HasBattery,
        int ChargePercent,
        PowerChargeState ChargeState,
        bool IsPluggedIn,
        bool IsEnergySaverOn)
    {
        public static PowerStatusSnapshot Unavailable { get; } =
            new(false, false, 0, PowerChargeState.Unknown, false, false);

        public static PowerStatusSnapshot NoBattery { get; } =
            new(true, false, 0, PowerChargeState.Unknown, true, false);
    }
}
