using System;
using System.IO;
using Microsoft.Win32;
using IslandTaskbar.Adapters.Interfaces;

namespace IslandTaskbar.Adapters.Implementations;

/// <summary>Uses the supported per-user Run key for the current unpackaged Win32/WinUI application.</summary>
internal sealed class WindowsStartupRegistration : IStartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "IslandTaskbar";
    private readonly string _command;

    internal WindowsStartupRegistration(string? executablePath = null)
    {
        string path = executablePath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("The IslandTaskbar executable path could not be determined.");
        _command = BuildCommand(path);
    }

    internal static string BuildCommand(string executablePath) =>
        "\"" + Path.GetFullPath(executablePath) + "\" --native-taskbar";

    public bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows sign-in startup is available only on Windows.");
        using RegistryKey? run = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        if (run is null) return false;
        object? value = run.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return false;
        if (value is string command && string.Equals(command, _command, StringComparison.OrdinalIgnoreCase)) return true;
        throw new IOException("The IslandTaskbar Windows startup entry is owned by another command.");
    }

    public void SetEnabled(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows sign-in startup is available only on Windows.");
        if (!enabled)
        {
            using RegistryKey? existing = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (existing is null) return;
            object? value = existing.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null) return;
            EnsureOwned(value);
            existing.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        using RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new IOException("The current user's Windows startup key could not be opened.");
        object? current = run.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (current is string command && string.Equals(command, _command, StringComparison.OrdinalIgnoreCase)) return;
        if (current is not null) EnsureOwned(current);
        run.SetValue(ValueName, _command, RegistryValueKind.String);
    }

    private void EnsureOwned(object value)
    {
        if (value is not string command || !string.Equals(command, _command, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The IslandTaskbar Windows startup entry is owned by another command.");
    }
}
