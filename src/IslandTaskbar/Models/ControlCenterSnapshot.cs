namespace IslandTaskbar.Models
{
    internal enum RadioCapabilityStatus
    {
        Unknown,
        Available,
        Unsupported,
        AccessDenied
    }

    internal readonly record struct RadioControlState(
        bool IsSupported,
        bool CanToggle,
        bool IsOn,
        RadioCapabilityStatus AccessStatus,
        string Detail)
    {
        internal static readonly RadioControlState Unavailable =
            new(false, false, false, RadioCapabilityStatus.Unsupported, "Not available on this PC");
    }

    internal readonly record struct BrightnessState(
        bool IsSupported,
        int Percent,
        uint MinimumRaw,
        uint MaximumRaw)
    {
        internal static readonly BrightnessState Unsupported = new(false, 0, 0, 0);
    }

    internal sealed record ControlCenterSnapshot(
        bool IsProbed,
        RadioControlState Wifi,
        RadioControlState Bluetooth,
        BrightnessState Brightness,
        bool IsEnergySaverOn = false)
    {
        internal static readonly ControlCenterSnapshot Initial = new(
            false,
            RadioControlState.Unavailable,
            RadioControlState.Unavailable,
            BrightnessState.Unsupported,
            false);
    }

    internal enum ControlCenterTarget
    {
        NetworkSettings,
        WifiSettings,
        BluetoothSettings,
        DisplaySettings,
        NightLightSettings,
        PowerSettings,
        SoundSettings,
        AirplaneModeSettings,
        BatterySaverSettings,
        HotspotSettings,
        FocusSettings
    }
}
