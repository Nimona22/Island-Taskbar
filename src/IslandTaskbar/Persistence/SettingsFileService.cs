using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence;

/// <summary>Versioned, atomic per-user persistence for the implemented US-013 startup preference.</summary>
internal sealed class SettingsFileService : ISettingsFileStore
{
    private const int CurrentSchemaVersion = 1;
    private readonly string _path;
    private readonly string _lockPath;

    internal SettingsFileService(string? isolatedDirectory = null)
    {
        string directory = isolatedDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IslandTaskbar");
        _path = Path.Combine(directory, "settings.json");
        _lockPath = _path + ".lock";
    }

    public SettingsLoadResult Load()
    {
        try
        {
            if (!File.Exists(_path)) return new(Settings.Defaults, true, null, null);
            byte[] bytes = File.ReadAllBytes(_path);
            Settings settings = Parse(bytes);
            return new(settings, true, null, RevisionOf(bytes));
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            return new(Settings.Defaults, false,
                "Saved settings could not be read safely. Repair or remove settings.json before changing startup behavior.", null);
        }
    }

    public string Save(bool launchOnLogin, string? expectedRevision)
    {
        string? directory = Path.GetDirectoryName(_path);
        if (string.IsNullOrEmpty(directory)) throw new InvalidOperationException("The settings path has no parent directory.");
        Directory.CreateDirectory(directory);

        using var lease = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        byte[]? current = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
        if (current is not null) _ = Parse(current); // Never replace corrupt, unsupported, or unknown user data.
        string? currentRevision = current is null ? null : RevisionOf(current);
        if (!string.Equals(currentRevision, expectedRevision, StringComparison.Ordinal))
            throw new IOException("Settings changed elsewhere. Reopen Settings before changing startup behavior.");

        byte[] next = JsonSerializer.SerializeToUtf8Bytes(new SettingsDocument(CurrentSchemaVersion,
            new StartupDocument(launchOnLogin)), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(next);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
            return RevisionOf(next);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Settings Parse(byte[] bytes)
    {
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement root = document.RootElement;
        ValidateProperties(root, "schemaVersion", "startup");
        JsonElement version = root.GetProperty("schemaVersion");
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int schemaVersion) ||
            schemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException("The settings schema version is unsupported.");

        JsonElement startup = root.GetProperty("startup");
        ValidateProperties(startup, "launchOnLogin");
        JsonElement launch = startup.GetProperty("launchOnLogin");
        if (launch.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("The login startup setting must be a Boolean.");
        return new(schemaVersion, launch.GetBoolean());
    }

    private static void ValidateProperties(JsonElement element, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Settings must be a JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw new InvalidDataException("Settings contain a duplicate property.");
            if (Array.IndexOf(allowed, property.Name) < 0)
                throw new InvalidDataException("Settings contain an unsupported property.");
        }
        if (seen.Count != allowed.Length) throw new InvalidDataException("Settings are missing a required property.");
    }

    private static string RevisionOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or System.Security.SecurityException;

    private sealed record SettingsDocument(int SchemaVersion, StartupDocument Startup);
    private sealed record StartupDocument(bool LaunchOnLogin);
}
