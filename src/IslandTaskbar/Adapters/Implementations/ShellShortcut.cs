using System;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations
{
    internal readonly record struct ShellKeyInput(ushort Key, bool IsKeyUp);

    /// <summary>Documented shortcut payloads and conservative handling of a partially inserted prefix.</summary>
    internal static class ShellShortcut
    {
        internal static ShellExperienceResult Send(ShellExperience experience, Func<ShellKeyInput[], uint> send)
        {
            (ushort modifier, ushort key) = experience switch
            {
                ShellExperience.Start => ((ushort)0x11, (ushort)0x1B), // Ctrl+Esc
                ShellExperience.Search => ((ushort)0x5B, (ushort)0x53), // Win+S
                ShellExperience.QuickSettings => ((ushort)0x5B, (ushort)0x41), // Win+A
                _ => throw new ArgumentOutOfRangeException(nameof(experience))
            };
            return SendChord(modifier, key, send);
        }

        internal static ShellExperienceResult SendQuickSettings(Func<ShellKeyInput[], uint> send) =>
            Send(ShellExperience.QuickSettings, send);

        internal static ShellExperienceResult SendNotificationCenter(Func<ShellKeyInput[], uint> send) =>
            SendChord(0x5B, 0x4E, send); // Win+N

        internal static ShellExperienceResult SendCast(Func<ShellKeyInput[], uint> send) =>
            SendChord(0x5B, 0x4B, send); // Win+K

        internal static ShellExperienceResult SendProject(Func<ShellKeyInput[], uint> send) =>
            SendChord(0x5B, 0x50, send); // Win+P

        internal static ShellExperienceResult SendChord(ushort modifier, ushort key, Func<ShellKeyInput[], uint> send)
        {
            ShellKeyInput[] inputs = { new(modifier, false), new(key, false), new(key, true), new(modifier, true) };
            uint sent = send(inputs);
            if (sent == inputs.Length) return new(ShellExperienceStatus.Accepted);
            if (sent == 0) return new(ShellExperienceStatus.Denied);
            // Do not replay a potentially accepted shortcut or release unrelated physical keys.
            send(sent == 2 ? new[] { new ShellKeyInput(key, true), new ShellKeyInput(modifier, true) }
                : new[] { new ShellKeyInput(modifier, true) });
            return new(ShellExperienceStatus.OutcomeUnknown);
        }
    }
}
