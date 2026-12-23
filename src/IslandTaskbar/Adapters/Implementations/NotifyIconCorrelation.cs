using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Pure deterministic matching between live UIA NotifyItemIcon tooltips and read-only
    /// HKCU\Control Panel\NotifyIconSettings metadata (US-019, D-018).
    /// </summary>
    internal static class NotifyIconCorrelation
    {
        internal static bool IsValidPng(byte[]? bytes) => TrayItemSnapshot.IsValidPng(bytes);

        private static readonly (string Keyword, string IconGuid)[] KnownWindowsTrayGuids =
        {
            ("bluetooth", "{6DA68F06-00F1-4E6E-8158-7F1FFD4F9DB9}"),
            ("windows security", "{BA82E2DC-F405-47AD-B032-CF0FAA0E3933}"),
            ("safely remove hardware", "{7820AE78-23E3-4229-82C1-E41CB67D5B9C}")
        };

        private static readonly (string GuidPrefix, string Label)[] KnownFolderPrefixes =
        {
            ("{6D809377-6AF0-444B-8957-A3773F02200E}", "ProgramFiles"),
            ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", "ProgramFiles(x86)"),
            ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", "System32"),
            ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", "Windows")
        };

        internal static string? ComputeIconHash(byte[]? pngBytes)
        {
            if (!IsValidPng(pngBytes)) return null;
            return Convert.ToHexString(SHA256.HashData(pngBytes!));
        }

        internal static string? CleanExecutablePath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string trimmed = rawPath.Trim();
            foreach (var (prefix, label) in KnownFolderPrefixes)
            {
                if (trimmed.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
                    return label + trimmed.Substring(prefix.Length);
            }
            return trimmed;
        }

        internal static string? ExtractExecutableName(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string trimmed = rawPath.Trim();
            int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            string fileName = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            string leaf = Path.GetFileNameWithoutExtension(fileName);
            return string.IsNullOrWhiteSpace(leaf) ? null : leaf.ToLowerInvariant();
        }

        internal static string ExtractDisplayName(string? tooltip)
        {
            if (string.IsNullOrWhiteSpace(tooltip)) return "Tray item";
            string[] lines = tooltip.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (!string.IsNullOrEmpty(trimmed)) return trimmed;
            }
            return "Tray item";
        }

        internal static string NormalizeTooltip(string? tooltip)
        {
            if (string.IsNullOrWhiteSpace(tooltip)) return string.Empty;
            string[] lines = tooltip.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var cleaned = new List<string>(lines.Length);
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (!string.IsNullOrEmpty(trimmed)) cleaned.Add(trimmed);
            }
            return string.Join("\n", cleaned);
        }

        private static bool? SecurityHealthy(string? tooltip)
        {
            if (tooltip is null) return null;
            string state = tooltip.Replace("no actions needed", "", StringComparison.OrdinalIgnoreCase);
            if (state.Contains("actions", StringComparison.OrdinalIgnoreCase) ||
                state.Contains("recommended", StringComparison.OrdinalIgnoreCase) ||
                state.Contains("attention", StringComparison.OrdinalIgnoreCase) ||
                state.Contains("warning", StringComparison.OrdinalIgnoreCase)) return false;
            return state.Length != tooltip.Length ? true : null;
        }

        internal static NotifyIconEntry? Match(string? liveTooltip, bool isOverflow, IReadOnlyList<NotifyIconEntry> entries)
        {
            if (entries.Count == 0) return null;
            string normalized = NormalizeTooltip(liveTooltip);
            if (string.IsNullOrEmpty(normalized)) return null;

            // Filter out historical/uninstalled/inactive registry subkeys.
            var active = entries.Where(e => e.IsProcessRunning).ToList();
            if (active.Count == 0) return null;

            string lowerTooltip = normalized.ToLowerInvariant();
            string lowerFirstLine = ExtractDisplayName(normalized).ToLowerInvariant();

            // 1. Exact known Windows tray IconGuid correlation.
            foreach (var (keyword, guid) in KnownWindowsTrayGuids)
            {
                if (lowerTooltip.Contains(keyword, StringComparison.Ordinal))
                {
                    var guidMatches = active.Where(e =>
                        string.Equals(e.IconGuid, guid, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (keyword == "windows security" && SecurityHealthy(normalized) is bool healthy)
                    {
                        var agreeing = active.Where(entry =>
                            (string.Equals(entry.IconGuid, guid, StringComparison.OrdinalIgnoreCase) ||
                             entry.InitialTooltip?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true) &&
                            SecurityHealthy(entry.InitialTooltip) == healthy).ToList();
                        if (agreeing.Count > 0) return PickUnambiguous(agreeing, isOverflow);
                    }
                    var winner = PickUnambiguous(guidMatches, isOverflow);
                    if (winner is not null) return winner;
                }
            }

            // 2. Exact InitialTooltip match (case-insensitive).
            var exactTooltip = active.Where(e =>
                !string.IsNullOrWhiteSpace(e.InitialTooltip) &&
                (string.Equals(e.InitialTooltip.Trim(), normalized, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(e.InitialTooltip.Trim(), lowerFirstLine, StringComparison.OrdinalIgnoreCase))).ToList();
            if (exactTooltip.Count > 0)
            {
                var winner = PickUnambiguous(exactTooltip, isOverflow);
                if (winner is not null) return winner;
            }

            // 3. Prefix InitialTooltip match (e.g., "Task Manager CPU 63%..." starts with "Task Manager").
            var prefixTooltip = active.Where(e =>
                !string.IsNullOrWhiteSpace(e.InitialTooltip) &&
                e.InitialTooltip.Trim().Length >= 3 &&
                lowerFirstLine.StartsWith(e.InitialTooltip.Trim().ToLowerInvariant(), StringComparison.Ordinal)).ToList();
            if (prefixTooltip.Count > 0)
            {
                var winner = PickUnambiguous(prefixTooltip, isOverflow);
                if (winner is not null) return winner;
            }

            // 4. Dynamic tooltip fallback: executable name token in live tooltip (e.g., "Open Gemini in Chrome" -> chrome).
            var exeMatches = active.Where(e =>
                !string.IsNullOrWhiteSpace(e.ExecutableName) &&
                e.ExecutableName.Length >= 3 &&
                !string.Equals(e.ExecutableName, "explorer", StringComparison.OrdinalIgnoreCase) &&
                ContainsToken(lowerTooltip, e.ExecutableName)).ToList();
            if (exeMatches.Count > 0)
            {
                return PickUnambiguous(exeMatches, isOverflow);
            }

            return null;
        }

        internal static string? ResolveExecutablePath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string trimmed = rawPath.Trim();
            foreach (var (prefix, label) in KnownFolderPrefixes)
            {
                if (!trimmed.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                string root = label switch
                {
                    "ProgramFiles" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "ProgramFiles(x86)" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "System32" => Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "Windows" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    _ => string.Empty
                };
                if (!string.IsNullOrEmpty(root))
                    return Path.GetFullPath(root + trimmed.Substring(prefix.Length));
            }
            return trimmed;
        }

        internal static string ResolveFallbackGlyph(string? tooltip)
        {
            if (string.IsNullOrWhiteSpace(tooltip)) return "\uE7E7";
            if (tooltip.Contains("windows security", StringComparison.OrdinalIgnoreCase))
                return SecurityHealthy(tooltip) == false ? "\uE7BA" : "\uEA18";
            if (tooltip.Contains("bluetooth", StringComparison.OrdinalIgnoreCase))
                return "\uE702";
            if (tooltip.Contains("safely remove hardware", StringComparison.OrdinalIgnoreCase) ||
                tooltip.Contains("usb", StringComparison.OrdinalIgnoreCase))
                return "\uE88E";
            if (tooltip.Contains("input indicator", StringComparison.OrdinalIgnoreCase) ||
                tooltip.Contains("touch keyboard", StringComparison.OrdinalIgnoreCase) ||
                tooltip.Contains("keyboard", StringComparison.OrdinalIgnoreCase))
                return "\uE765";
            if (tooltip.Contains("microphone", StringComparison.OrdinalIgnoreCase))
                return "\uE720";
            if (tooltip.Contains("location", StringComparison.OrdinalIgnoreCase))
                return "\uE81D";
            return "\uE7E7";
        }

        internal static byte[]? EncodeBgraAsPng(int width, int height, ReadOnlySpan<byte> bgra)
        {
            if (width <= 0 || height <= 0) return null;
            int expected;
            try { expected = checked(width * height * 4); }
            catch (OverflowException) { return null; }
            if (bgra.Length < expected) return null;

            int stride = checked(width * 4);
            byte[] scanlines = new byte[checked((stride + 1) * height)];
            for (int y = 0; y < height; y++)
            {
                int srcRow = y * stride;
                int dstRow = y * (stride + 1);
                scanlines[dstRow] = 0; // Filter type 0 (None)
                for (int x = 0; x < stride; x += 4)
                {
                    // PNG expects RGBA byte order; ApplicationIcon stores BGRA.
                    scanlines[dstRow + 1 + x] = bgra[srcRow + x + 2];
                    scanlines[dstRow + 1 + x + 1] = bgra[srcRow + x + 1];
                    scanlines[dstRow + 1 + x + 2] = bgra[srcRow + x];
                    scanlines[dstRow + 1 + x + 3] = bgra[srcRow + x + 3];
                }
            }

            byte[] compressed;
            using (var zlibBuffer = new MemoryStream())
            {
                using (var zlib = new ZLibStream(zlibBuffer, CompressionLevel.Fastest, leaveOpen: true))
                    zlib.Write(scanlines);
                compressed = zlibBuffer.ToArray();
            }

            using var output = new MemoryStream();
            output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            byte[] ihdr = new byte[13];
            WriteBigEndianInt32(ihdr, 0, width);
            WriteBigEndianInt32(ihdr, 4, height);
            ihdr[8] = 8; // 8-bit depth
            ihdr[9] = 6; // RGBA
            WritePngChunk(output, "IHDR"u8, ihdr);
            WritePngChunk(output, "IDAT"u8, compressed);
            WritePngChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
            return output.ToArray();
        }

        private static void WriteBigEndianInt32(Span<byte> buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static void WritePngChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> length = stackalloc byte[4];
            WriteBigEndianInt32(length, 0, data.Length);
            output.Write(length);
            output.Write(type);
            output.Write(data);

            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc32(crc, type);
            crc = UpdateCrc32(crc, data);
            crc ^= 0xFFFFFFFFu;
            Span<byte> crcBytes = stackalloc byte[4];
            WriteBigEndianInt32(crcBytes, 0, unchecked((int)crc));
            output.Write(crcBytes);
        }

        private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes)
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return crc;
        }

        internal static IReadOnlyList<TrayItemSnapshot> BuildSnapshots(
            IReadOnlyList<(string Tooltip, bool IsOverflow)> liveItems,
            IReadOnlyList<NotifyIconEntry> registryEntries) =>
            BuildSnapshots(liveItems, registryEntries, null);

        internal static IReadOnlyList<TrayItemSnapshot> BuildSnapshots(
            IReadOnlyList<(string Tooltip, bool IsOverflow)> liveItems,
            IReadOnlyList<NotifyIconEntry> registryEntries,
            Func<string, byte[]?>? exeIconPngProvider)
        {
            if (liveItems.Count == 0) return Array.Empty<TrayItemSnapshot>();

            var result = new List<TrayItemSnapshot>(liveItems.Count);
            var idCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var (rawTooltip, isOverflow) in liveItems)
            {
                string tooltip = NormalizeTooltip(rawTooltip);
                if (string.IsNullOrEmpty(tooltip)) continue;

                string displayName = ExtractDisplayName(tooltip);
                NotifyIconEntry? matched = Match(tooltip, isOverflow, registryEntries);
                byte[]? iconPng = matched is not null && IsValidPng(matched.IconPng) ? matched.IconPng : null;
                string fallbackGlyph = ResolveFallbackGlyph(tooltip);
                bool suppressExeFallback = false;
                if (tooltip.Contains("windows security", StringComparison.OrdinalIgnoreCase))
                {
                    bool? healthy = SecurityHealthy(tooltip);
                    bool? cachedHealthy = SecurityHealthy(matched?.InitialTooltip);
                    if (healthy == true && cachedHealthy != true || healthy == false && cachedHealthy == true)
                    {
                        iconPng = null;
                        suppressExeFallback = true;
                    }
                }
                if (iconPng is null && !suppressExeFallback && matched is not null && exeIconPngProvider is not null)
                {
                    string? resolvedPath = ResolveExecutablePath(matched.ExecutablePath);
                    string? exeName = ExtractExecutableName(resolvedPath);
                    if (!string.IsNullOrWhiteSpace(resolvedPath) &&
                        !string.Equals(exeName, "explorer", StringComparison.OrdinalIgnoreCase))
                    {
                        byte[]? extracted = exeIconPngProvider(resolvedPath);
                        if (IsValidPng(extracted)) iconPng = extracted;
                    }
                }
                string? iconHash = ComputeIconHash(iconPng);
                string? exePath = CleanExecutablePath(matched?.ExecutablePath);

                string scope = isOverflow ? "overflow" : "pinned";
                string baseKey = matched is not null
                    ? $"{scope}:{matched.KeyName}"
                    : $"{scope}:{SanitizeKey(displayName)}";
                idCounts.TryGetValue(baseKey, out int occurrence);
                idCounts[baseKey] = occurrence + 1;
                string id = occurrence == 0 ? baseKey : $"{baseKey}#{occurrence}";

                result.Add(new TrayItemSnapshot(id, tooltip, displayName, isOverflow, exePath, iconPng, iconHash, fallbackGlyph));
            }

            return result;
        }

        private static NotifyIconEntry? PickUnambiguous(List<NotifyIconEntry> candidates, bool isOverflow)
        {
            if (candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates[0];

            // Prefer entries whose promotion setting matches the live UIA container.
            var promotionMatched = candidates.Where(e => isOverflow ? e.IsPromoted != true : e.IsPromoted == true).ToList();
            var pool = promotionMatched.Count > 0 ? promotionMatched : candidates;
            if (pool.Count == 1) return pool[0];

            // If multiple active entries match with identical executable & icon (or only one has a valid PNG), still unambiguous.
            var withPng = pool.Where(e => IsValidPng(e.IconPng)).ToList();
            if (withPng.Count == 1) return withPng[0];

            var distinctHashes = withPng.Select(e => ComputeIconHash(e.IconPng)).Distinct(StringComparer.Ordinal).ToList();
            if (distinctHashes.Count == 1 && withPng.Count > 0) return withPng[0];

            // Ambiguous multi-icon collision: refuse to guess the wrong icon.
            return null;
        }

        private static bool ContainsToken(string haystack, string token)
        {
            int index = haystack.IndexOf(token, StringComparison.Ordinal);
            while (index >= 0)
            {
                bool leftOk = index == 0 || !char.IsLetterOrDigit(haystack[index - 1]);
                int end = index + token.Length;
                bool rightOk = end == haystack.Length || !char.IsLetterOrDigit(haystack[end]);
                if (leftOk && rightOk) return true;
                index = haystack.IndexOf(token, index + 1, StringComparison.Ordinal);
            }
            return false;
        }

        private static string SanitizeKey(string text)
        {
            var chars = text.Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '_')
                .Take(48)
                .ToArray();
            return chars.Length == 0 ? "item" : new string(chars);
        }
    }
}
