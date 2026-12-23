using System;
using System.IO;
using System.Text;

namespace IslandTaskbar.Services;

/// <summary>Tiny privacy-safe lifecycle exit trace (no window titles, usernames, or file paths).</summary>
internal static class LifecycleTrace
{
    internal const int MaxBytes = 32 * 1024;
    private static readonly object Gate = new();

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IslandTaskbar",
        "lifecycle.log");

    internal static void Write(string trigger, string? detail = null, string? logPath = null)
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(logPath) ? DefaultPath : logPath;
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            string safeTrigger = Sanitize(trigger);
            string line = string.IsNullOrWhiteSpace(detail)
                ? $"{DateTimeOffset.UtcNow:O} | {safeTrigger}{Environment.NewLine}"
                : $"{DateTimeOffset.UtcNow:O} | {safeTrigger} | {Sanitize(detail)}{Environment.NewLine}";
            byte[] encoded = Encoding.UTF8.GetBytes(line);

            lock (Gate)
            {
                TrimIfNeeded(path, encoded.Length);
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(encoded);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Diagnostics must never block shutdown or taskbar recovery.
        }
    }

    private static string Sanitize(string value) =>
        value.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static void TrimIfNeeded(string path, int incomingBytes)
    {
        if (!File.Exists(path)) return;
        var info = new FileInfo(path);
        if (info.Length + incomingBytes <= MaxBytes) return;

        int keepBytes = Math.Max(0, (MaxBytes / 2) - incomingBytes);
        if (keepBytes == 0)
        {
            File.WriteAllBytes(path, []);
            return;
        }

        byte[] existing = File.ReadAllBytes(path);
        int start = Math.Max(0, existing.Length - keepBytes);
        int newline = Array.IndexOf(existing, (byte)'\n', start);
        if (newline >= 0 && newline + 1 < existing.Length)
            start = newline + 1;
        File.WriteAllBytes(path, existing.AsSpan(start).ToArray());
    }
}
