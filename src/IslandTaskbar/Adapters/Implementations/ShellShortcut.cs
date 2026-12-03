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
            (int modifier, int key) = experience switch
            {
                ShellExperience.Start => (0x11, 0x1B), // Ctrl+Esc
                ShellExperience.Search => (0x5B, 0x53), // Win+S
                _ => throw new ArgumentOutOfRangeException(nameof(experience))
            };
            ShellKeyInput[] inputs = { new((ushort)modifier, false), new((ushort)key, false), new((ushort)key, true), new((ushort)modifier, true) };
            uint sent = send(inputs);
            if (sent == inputs.Length) return new(ShellExperienceStatus.Accepted);
            if (sent == 0) return new(ShellExperienceStatus.Denied);
            // Do not replay a potentially accepted shortcut or release unrelated physical keys.
            send(sent == 2 ? new[] { new ShellKeyInput((ushort)key, true), new ShellKeyInput((ushort)modifier, true) }
                : new[] { new ShellKeyInput((ushort)modifier, true) });
            return new(ShellExperienceStatus.OutcomeUnknown);
        }
    }
}
