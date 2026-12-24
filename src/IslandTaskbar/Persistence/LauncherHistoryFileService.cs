using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence
{
    /// <summary>
    /// Versioned, atomic per-user persistence for launcher recents, launch counts, and recent searches.
    /// Falls back gracefully to an empty snapshot on missing, corrupt, or read-only storage.
    /// </summary>
    internal sealed class LauncherHistoryFileService : ILauncherHistoryStore
    {
        private const int CurrentSchemaVersion = 1;
        internal const int MaxRecentSearches = 6;
        internal const int MaxRecentLaunches = 6;
        internal const int MaxLaunchCounts = 200;

        private readonly string _path;
        private readonly string _lockPath;

        internal LauncherHistoryFileService(string? isolatedDirectory = null)
        {
            string directory = isolatedDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IslandTaskbar");
            _path = Path.Combine(directory, "launcher-history.json");
            _lockPath = _path + ".lock";
        }

        public LauncherHistorySnapshot Load()
        {
            try
            {
                if (!File.Exists(_path)) return LauncherHistorySnapshot.Empty;
                byte[] bytes = File.ReadAllBytes(_path);
                return Normalize(Parse(bytes));
            }
            catch (Exception error) when (IsStorageFailure(error))
            {
                return LauncherHistorySnapshot.Empty;
            }
        }

        public void Save(LauncherHistorySnapshot snapshot)
        {
            if (snapshot is null) return;
            try
            {
                string? directory = Path.GetDirectoryName(_path);
                if (string.IsNullOrEmpty(directory)) return;
                Directory.CreateDirectory(directory);

                LauncherHistorySnapshot normalized = Normalize(snapshot);
                using var lease = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
                    new HistoryDocument(
                        CurrentSchemaVersion,
                        normalized.LaunchCounts,
                        normalized.RecentLaunchKeys,
                        normalized.RecentSearches),
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

                string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        4096, FileOptions.WriteThrough))
                    {
                        stream.Write(bytes);
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, _path, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (Exception error) when (IsStorageFailure(error) || error is InvalidOperationException)
            {
                // Read-only or locked storage must never break launching or searching.
            }
        }

        internal static LauncherHistorySnapshot Normalize(LauncherHistorySnapshot snapshot)
        {
            var recentLaunches = NormalizeUniqueList(snapshot.RecentLaunchKeys, MaxRecentLaunches);
            var recentSearches = NormalizeUniqueList(snapshot.RecentSearches, MaxRecentSearches);
            var recencyIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < recentLaunches.Count; i++)
                recencyIndex[recentLaunches[i]] = i;

            var mergedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (snapshot.LaunchCounts is not null)
            {
                foreach (var entry in snapshot.LaunchCounts)
                {
                    string key = (entry.Key ?? "").Trim();
                    if (key.Length == 0 || entry.Value <= 0) continue;
                    if (!mergedCounts.TryGetValue(key, out int existing) || entry.Value > existing)
                        mergedCounts[key] = entry.Value;
                }
            }

            if (mergedCounts.Count > MaxLaunchCounts)
            {
                var capped = new Dictionary<string, int>(MaxLaunchCounts, StringComparer.OrdinalIgnoreCase);
                foreach (var entry in mergedCounts
                    .OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => recencyIndex.TryGetValue(pair.Key, out int idx) ? idx : int.MaxValue)
                    .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(MaxLaunchCounts))
                {
                    capped[entry.Key] = entry.Value;
                }
                mergedCounts = capped;
            }

            return new LauncherHistorySnapshot(mergedCounts, recentLaunches, recentSearches);
        }

        private static List<string> NormalizeUniqueList(IReadOnlyList<string>? items, int maxCount)
        {
            var result = new List<string>(Math.Min(items?.Count ?? 0, maxCount));
            if (items is null || maxCount <= 0) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in items)
            {
                string trimmed = (raw ?? "").Trim();
                if (trimmed.Length == 0 || !seen.Add(trimmed)) continue;
                result.Add(trimmed);
                if (result.Count >= maxCount) break;
            }
            return result;
        }

        private static LauncherHistorySnapshot Parse(byte[] bytes)
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Launcher history must be a JSON object.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    throw new InvalidDataException("Launcher history contains duplicate properties.");
                if (property.Name is not ("schemaVersion" or "launchCounts" or "recentLaunchKeys" or "recentSearches"))
                    throw new InvalidDataException("Launcher history contains an unsupported property.");
            }

            if (!root.TryGetProperty("schemaVersion", out JsonElement version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out int schemaVersion)
                || schemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException("The launcher history schema version is unsupported.");
            }

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("launchCounts", out JsonElement countsElement))
            {
                if (countsElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Launcher launchCounts must be a JSON object.");
                foreach (JsonProperty property in countsElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out int count))
                        throw new InvalidDataException("Launcher launch count must be an integer.");
                    if (count > 0 && !string.IsNullOrWhiteSpace(property.Name))
                        counts[property.Name.Trim()] = count;
                }
            }

            List<string> recentLaunchKeys = ParseStringList(root, "recentLaunchKeys");
            List<string> recentSearches = ParseStringList(root, "recentSearches");
            return new LauncherHistorySnapshot(counts, recentLaunchKeys, recentSearches);
        }

        private static List<string> ParseStringList(JsonElement root, string propertyName)
        {
            var result = new List<string>();
            if (!root.TryGetProperty(propertyName, out JsonElement array)) return result;
            if (array.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"Launcher {propertyName} must be a JSON array.");
            foreach (JsonElement item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException($"Launcher {propertyName} entries must be strings.");
                string? value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    result.Add(value.Trim());
            }
            return result;
        }

        private static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException
            or JsonException or InvalidDataException or SecurityException or ArgumentException;

        private sealed record HistoryDocument(
            int SchemaVersion,
            IReadOnlyDictionary<string, int> LaunchCounts,
            IReadOnlyList<string> RecentLaunchKeys,
            IReadOnlyList<string> RecentSearches);
    }
}
