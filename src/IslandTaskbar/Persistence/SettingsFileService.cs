using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence;

/// <summary>Versioned, atomic per-user persistence for the US-013 startup and US-000 completion preferences (D-006 / OD-012).</summary>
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
                "Saved settings could not be read safely. Repair or remove settings.json before changing preferences.", null);
        }
    }

    public string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted = null)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted, audioReactiveWaveform: null, statusPopups: null, customization: null);

    public string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted, audioReactiveWaveform, statusPopups: null, customization: null);

    public string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform, bool? statusPopups = null)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted, audioReactiveWaveform, statusPopups, customization: null);

    public string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform, bool? statusPopups, CustomizationSettings? customization)
    {
        if (customization is not null)
        {
            if (!Enum.IsDefined(customization.AccentTheme))
                throw new ArgumentOutOfRangeException(nameof(customization), "Unsupported accent theme.");
            if (!Enum.IsDefined(customization.TaskbarWidth))
                throw new ArgumentOutOfRangeException(nameof(customization), "Unsupported taskbar width mode.");
            if (!CustomizationSettings.IsValidAutoDismissDelayMs(customization.AutoDismissDelayMs))
                throw new ArgumentOutOfRangeException(nameof(customization), "Unsupported auto-dismiss delay.");
        }
        string? directory = Path.GetDirectoryName(_path);
        if (string.IsNullOrEmpty(directory)) throw new InvalidOperationException("The settings path has no parent directory.");
        Directory.CreateDirectory(directory);

        using var lease = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        byte[]? current = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
        Settings existing = current is null ? Settings.Defaults : Parse(current); // Never replace corrupt, unsupported, or unknown user data.
        string? currentRevision = current is null ? null : RevisionOf(current);
        if (!string.Equals(currentRevision, expectedRevision, StringComparison.Ordinal))
            throw new IOException("Settings changed elsewhere. Reopen Settings before changing preferences.");

        CustomizationSettings nextCustomization = customization ?? existing.EffectiveCustomization;
        byte[] next = JsonSerializer.SerializeToUtf8Bytes(new SettingsDocument(CurrentSchemaVersion,
            new StartupDocument(launchOnLogin),
            new FirstRunDocument(firstRunCompleted ?? existing.FirstRunCompleted),
            new VisualizationDocument(audioReactiveWaveform ?? existing.AudioReactiveWaveform),
            new NotificationsDocument(statusPopups ?? existing.StatusPopups),
            new CustomizationDocument(
                AccentThemeToWire(nextCustomization.AccentTheme),
                TaskbarWidthToWire(nextCustomization.TaskbarWidth),
                nextCustomization.AutoDismissDelayMs)),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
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
        ValidateProperties(root, new[] { "schemaVersion", "startup", "firstRun", "visualization", "notifications", "customization" }, requireAll: false);
        if (!root.TryGetProperty("schemaVersion", out _) || !root.TryGetProperty("startup", out _))
            throw new InvalidDataException("Settings are missing a required property.");
        JsonElement version = root.GetProperty("schemaVersion");
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int schemaVersion) ||
            schemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException("The settings schema version is unsupported.");

        JsonElement startup = root.GetProperty("startup");
        ValidateProperties(startup, new[] { "launchOnLogin" }, requireAll: true);
        JsonElement launch = startup.GetProperty("launchOnLogin");
        if (launch.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("The login startup setting must be a Boolean.");
        bool completed = false;
        if (root.TryGetProperty("firstRun", out JsonElement firstRun))
        {
            ValidateProperties(firstRun, new[] { "completed" }, requireAll: true);
            JsonElement value = firstRun.GetProperty("completed");
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("First-run completion must be a Boolean.");
            completed = value.GetBoolean();
        }
        bool audioReactiveWaveform = true;
        if (root.TryGetProperty("visualization", out JsonElement visualization))
        {
            ValidateProperties(visualization, new[] { "audioReactiveWaveform" }, requireAll: true);
            JsonElement waveform = visualization.GetProperty("audioReactiveWaveform");
            if (waveform.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Audio-reactive waveform setting must be a Boolean.");
            audioReactiveWaveform = waveform.GetBoolean();
        }
        bool statusPopups = true;
        if (root.TryGetProperty("notifications", out JsonElement notifications))
        {
            ValidateProperties(notifications, new[] { "statusPopups" }, requireAll: true);
            JsonElement popups = notifications.GetProperty("statusPopups");
            if (popups.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Temporary status notification setting must be a Boolean.");
            statusPopups = popups.GetBoolean();
        }
        CustomizationSettings customization = CustomizationSettings.Defaults;
        if (root.TryGetProperty("customization", out JsonElement customizationElement))
        {
            ValidateProperties(customizationElement, new[] { "accentTheme", "taskbarWidth", "autoDismissDelayMs" }, requireAll: false);
            AccentTheme accentTheme = customization.AccentTheme;
            if (customizationElement.TryGetProperty("accentTheme", out JsonElement accentElement))
            {
                if (accentElement.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Accent theme must be a string.");
                accentTheme = accentElement.GetString() switch
                {
                    "default" => AccentTheme.Default,
                    "system" => AccentTheme.SystemAccent,
                    "ocean" => AccentTheme.OceanBlue,
                    _ => throw new InvalidDataException("Unsupported accent theme value.")
                };
            }
            TaskbarWidthMode taskbarWidth = customization.TaskbarWidth;
            if (customizationElement.TryGetProperty("taskbarWidth", out JsonElement widthElement))
            {
                if (widthElement.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Taskbar width must be a string.");
                taskbarWidth = widthElement.GetString() switch
                {
                    "compact" => TaskbarWidthMode.Compact,
                    "wide" => TaskbarWidthMode.Wide,
                    _ => throw new InvalidDataException("Unsupported taskbar width value.")
                };
            }
            int autoDismissDelayMs = customization.AutoDismissDelayMs;
            if (customizationElement.TryGetProperty("autoDismissDelayMs", out JsonElement delayElement))
            {
                if (delayElement.ValueKind != JsonValueKind.Number || !delayElement.TryGetInt32(out autoDismissDelayMs)
                    || !CustomizationSettings.IsValidAutoDismissDelayMs(autoDismissDelayMs))
                    throw new InvalidDataException("Auto-dismiss delay must be 1000, 1500, or 3000.");
            }
            customization = new(accentTheme, taskbarWidth, autoDismissDelayMs);
        }
        return new(schemaVersion, launch.GetBoolean(), completed, audioReactiveWaveform, statusPopups, customization);
    }

    private static void ValidateProperties(JsonElement element, string[] allowed, bool requireAll)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Settings must be a JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw new InvalidDataException("Settings contain a duplicate property.");
            if (Array.IndexOf(allowed, property.Name) < 0)
                throw new InvalidDataException("Settings contain an unsupported property.");
        }
        if (requireAll && seen.Count != allowed.Length) throw new InvalidDataException("Settings are missing a required property.");
    }

    private static string RevisionOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or System.Security.SecurityException;

    private static string AccentThemeToWire(AccentTheme theme) => theme switch
    {
        AccentTheme.Default => "default",
        AccentTheme.SystemAccent => "system",
        AccentTheme.OceanBlue => "ocean",
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };

    private static string TaskbarWidthToWire(TaskbarWidthMode width) => width switch
    {
        TaskbarWidthMode.Compact => "compact",
        TaskbarWidthMode.Wide => "wide",
        _ => throw new ArgumentOutOfRangeException(nameof(width))
    };

    private sealed record SettingsDocument(int SchemaVersion, StartupDocument Startup, FirstRunDocument FirstRun, VisualizationDocument Visualization, NotificationsDocument Notifications, CustomizationDocument Customization);
    private sealed record FirstRunDocument(bool Completed);
    private sealed record StartupDocument(bool LaunchOnLogin);
    private sealed record VisualizationDocument(bool AudioReactiveWaveform);
    private sealed record NotificationsDocument(bool StatusPopups);
    private sealed record CustomizationDocument(string AccentTheme, string TaskbarWidth, int AutoDismissDelayMs);
}
