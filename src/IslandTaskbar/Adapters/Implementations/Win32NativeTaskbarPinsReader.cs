using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Reads top-level *.lnk entries from the native Windows taskbar pinned directory.
    /// Keeps target validation, deduplication, and icon resolution in PinManagerService / Win32ApplicationResolver.
    /// </summary>
    internal sealed class Win32NativeTaskbarPinsReader : INativeTaskbarPinsReader
    {
        private const string SelfShortcutName = "IslandTaskbar";
        private readonly string _directoryPath;
        private readonly Func<string, bool> _isSelfShortcut;

        public Win32NativeTaskbarPinsReader(string? directoryPath = null, Func<string, bool>? isSelfShortcut = null)
        {
            _directoryPath = string.IsNullOrWhiteSpace(directoryPath)
                ? GetDefaultDirectoryPath()
                : Path.GetFullPath(directoryPath);
            _isSelfShortcut = isSelfShortcut ?? IsDefaultSelfShortcut;
        }

        public static string GetDefaultDirectoryPath() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

        public IReadOnlyList<LaunchReference> ReadPinnedShortcuts()
        {
            if (string.IsNullOrWhiteSpace(_directoryPath) || !Directory.Exists(_directoryPath))
                return Array.Empty<LaunchReference>();

            List<string> files;
            try
            {
                files = new List<string>(Directory.EnumerateFiles(_directoryPath, "*.lnk", SearchOption.TopDirectoryOnly));
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                Debug.WriteLine($"Native taskbar pin directory could not be read: {failure.GetType().Name}.");
                return Array.Empty<LaunchReference>();
            }

            files.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(left), Path.GetFileName(right)));

            var result = new List<LaunchReference>(files.Count);
            foreach (string file in files)
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(file); }
                catch (Exception failure) when (failure is ArgumentException or NotSupportedException or PathTooLongException)
                { continue; }

                if (IsDefaultSelfShortcut(fullPath) || _isSelfShortcut(fullPath))
                    continue;

                result.Add(new LaunchReference(LaunchReferenceKind.Shortcut, fullPath));
            }
            return result;
        }

        private static bool IsDefaultSelfShortcut(string fullPath) =>
            string.Equals(Path.GetFileNameWithoutExtension(fullPath), SelfShortcutName, StringComparison.OrdinalIgnoreCase);
    }
}
