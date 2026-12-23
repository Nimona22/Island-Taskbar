using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations
{
    internal sealed class Win32InstalledAppsCatalog(Func<LaunchReference, CancellationToken,
        Task<(LaunchReference Target, string Arguments, ApplicationIcon? Icon)?>> resolve) : IInstalledAppsCatalog
    {
        private static readonly string[] Exclusions =
            ["IslandTaskbar", "Uninstall", "Remove", "Setup", "Help", "Documentation", "Readme", "Read Me"];

        internal static bool IsAppName(string name) => !string.IsNullOrWhiteSpace(name) &&
            !Exclusions.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (name.Length == prefix.Length || !char.IsLetterOrDigit(name[prefix.Length])));

        public Task<IReadOnlyList<InstalledAppCandidate>> GetInstalledAppsAsync(CancellationToken cancellationToken) =>
            Task.Run(() => ResolvePathsAsync(ShortcutPaths(cancellationToken), cancellationToken), cancellationToken);

        private static IEnumerable<string> ShortcutPaths(CancellationToken token)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                token.ThrowIfCancellationRequested();
                string root = Environment.GetFolderPath(folder);
                if (!Directory.Exists(root)) continue;
                string[] files;
                try { files = Directory.GetFiles(root, "*.lnk", options); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
                foreach (string file in files) yield return file;
            }
        }

        internal async Task<IReadOnlyList<InstalledAppCandidate>> ResolvePathsAsync(IEnumerable<string> paths, CancellationToken token)
        {
            var apps = new List<InstalledAppCandidate>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<(LaunchReference, string)>();
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileNameWithoutExtension(path).Trim();
                if (!IsAppName(name) || names.Contains(name)) continue;
                var source = new LaunchReference(LaunchReferenceKind.Shortcut, path);
                var result = await resolve(source, token).ConfigureAwait(false);
                if (result is not { } app || !targets.Add((app.Target, app.Arguments))) continue;
                names.Add(name);
                apps.Add(new(name, path, source, app.Icon));
            }
            apps.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.DisplayName, right.DisplayName));
            return apps;
        }
    }
}
