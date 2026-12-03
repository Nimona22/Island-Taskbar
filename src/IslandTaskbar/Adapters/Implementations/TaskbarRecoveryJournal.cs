using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;

namespace IslandTaskbar.Adapters.Implementations;

internal sealed record TaskbarRecoveryRecord(int SchemaVersion, string UserSid, int SessionId,
    int MainProcessId, long MainStartedUtcTicks, int HelperProcessId, long HelperStartedUtcTicks,
    DateTime CreatedUtc, string Status, TaskbarVisibilityState Snapshot);

/// <summary>Task2: versioned, owner-only, current-user DPAPI recovery data; never a guessed replacement snapshot.</summary>
internal static class TaskbarRecoveryJournal
{
    private sealed record Envelope(int SchemaVersion, string Protection, string Ciphertext);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("IslandTaskbar.TaskbarRecovery.v1");
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IslandTaskbar", "Recovery");
    private static SecurityIdentifier CurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new IOException("The current Windows user identity is unavailable.");
    }
    private static int CurrentSession()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }
    internal static string PathFor(TaskbarVisibilityState state) => Path.Combine(Root,
        $"{(state.Surrogate ? "surrogate" : "native")}-{CurrentSession()}-{state.TransactionId:N}.recovery.json");

    internal static void SaveNew(TaskbarVisibilityState state, int mainPid, long mainStarted)
    {
        using var helper = Process.GetCurrentProcess();
        var record = new TaskbarRecoveryRecord(1, CurrentSid().Value, helper.SessionId,
            mainPid, mainStarted, helper.Id, helper.StartTime.ToUniversalTime().Ticks,
            DateTime.UtcNow, "Active", state);
        ValidateRecord(record);
        Write(record, createNew: true);
    }

    internal static bool Exists(TaskbarVisibilityState state) => File.Exists(PathFor(state));
    internal static bool PreservesMarkers(TaskbarVisibilityState state)
    {
        string path = PathFor(state);
        return File.Exists(path) && Read(path).Status == "Active";
    }

    internal static TaskbarRecoveryRecord Read(string path)
    {
        path = ValidatePath(path);
        ValidateDirectory(create: false);
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Recovery files must not be links or reparse points.");
        ValidateAcl(info.GetAccessControl());
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 1 or > 262144) throw new InvalidDataException("Invalid recovery record length; the file was retained.");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes)
            ?? throw new InvalidDataException("Recovery envelope is missing.");
        if (envelope.SchemaVersion != 1 || envelope.Protection != "DPAPI.CurrentUser")
            throw new InvalidDataException("Unsupported recovery envelope; the file was retained.");
        byte[] plaintext = Protect(Convert.FromBase64String(envelope.Ciphertext), decrypt: true);
        try
        {
            var record = JsonSerializer.Deserialize<TaskbarRecoveryRecord>(plaintext)
                ?? throw new InvalidDataException("Recovery data is missing.");
            ValidateRecord(record);
            if (!string.Equals(path, PathFor(record.Snapshot), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Recovery identity does not match its file name; no windows were changed.");
            return record;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    internal static void MarkRestoration(TaskbarVisibilityState state, bool exact)
    {
        string path = PathFor(state);
        if (!File.Exists(path)) return;
        var record = Read(path);
        if (JsonSerializer.Serialize(record.Snapshot) != JsonSerializer.Serialize(state))
            throw new InvalidDataException("The durable snapshot differs from the transaction being restored.");
        if (record.Status == "Restored") return;
        Write(record with { Status = exact ? "Restored" : "RetiredStale" }, createNew: false);
    }

    internal static void DeleteRestored(TaskbarVisibilityState state)
    {
        string path = PathFor(state);
        if (File.Exists(path) && Read(path).Status == "Restored") File.Delete(path);
    }

    internal static string[] NativeRecords()
    {
        if (!Directory.Exists(Root)) return [];
        ValidateDirectory(create: false);
        return Directory.GetFiles(Root, $"native-{CurrentSession()}-*.recovery.json");
    }

    internal static void RefuseUnrecoveredNative(TaskbarVisibilityState state)
    {
        if (state.Surrogate) return;
        foreach (string path in NativeRecords())
        {
            if (Read(path).Status == "Active")
                throw new IOException("A previous native recovery record is unresolved. Close IslandTaskbar and run IslandTaskbar.RecoveryHelper.exe --restore-saved. Retained record: " + path);
        }
    }

    internal static TaskbarLifecycleResult RestoreSaved(string path)
    {
        try
        {
            path = ValidatePath(path);
            if (!File.Exists(path)) return TaskbarLifecycleResult.Success("No saved record remains; no windows were changed.");
            var record = Read(path);
            if (record.Status == "RetiredStale")
                return TaskbarLifecycleResult.Failure(StaleInstructions(path));
            using var reservation = new System.Threading.Mutex(false, record.Snapshot.OwnershipReservation, out bool created);
            if (!created || IsLive(record.MainProcessId, record.MainStartedUtcTicks) || IsLive(record.HelperProcessId, record.HelperStartedUtcTicks))
                return TaskbarLifecycleResult.Failure("The original app or recovery owner is still active. Close the app normally and let recovery finish; do not run two restorers. Record retained: " + path);
            var native = new Win32TaskbarVisibilityController(record.Snapshot.Surrogate
                ? record.Snapshot.Windows.Select(window => (nint)window.Handle).ToArray() : null, record.Snapshot.AppBarState);
            if (record.Status == "Restored")
            {
                // Restoration was durably verified previously. Retry cleanup without reapplying visibility.
                var cleanup = native.ReleaseProtection(record.Snapshot);
                if (!cleanup.Succeeded) return cleanup;
                DeleteRestored(record.Snapshot);
                return TaskbarLifecycleResult.Success("Previously verified restoration cleanup completed; no visibility writes were made.");
            }
            native.ValidateRecoveryTargets(record.Snapshot); // Preflight ALL identities before the first write.
            return native.RestoreExact(record.Snapshot);
        }
        catch (Exception error)
        {
            return TaskbarLifecycleResult.Failure("Saved recovery was refused or could not complete: " + error.Message +
                " Recovery data was retained. Do not edit the file or substitute HWND/PID values. Run --inspect-saved with the same path; if identities changed, preserve the record for diagnosis rather than changing replacement windows.");
        }
    }

    private static string StaleInstructions(string path) =>
        "The original window identity is no longer valid. No replacement window was changed. Keep this record for diagnosis: " + path +
        ". Use --inspect-saved to view its captured identities. This snapshot cannot safely authorize changes to newly created taskbars; do not edit it or substitute handles.";

    private static bool IsLive(int pid, long started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            _ = process.SafeHandle;
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static void ValidateRecord(TaskbarRecoveryRecord record)
    {
        if (record.SchemaVersion != 1 || record.UserSid != CurrentSid().Value || record.SessionId != CurrentSession() ||
            record.MainProcessId <= 0 || record.MainStartedUtcTicks <= 0 || record.HelperProcessId <= 0 || record.HelperStartedUtcTicks <= 0 ||
            record.Status is not ("Active" or "Restored" or "RetiredStale"))
            throw new InvalidDataException("Invalid recovery schema, owner, session, status or process identity.");
        Win32TaskbarVisibilityController.ValidateState(record.Snapshot);
    }

    private static string ValidatePath(string path)
    {
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(path), Root, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(Path.GetFileName(path), @"^(native|surrogate)-\d+-[0-9a-f]{32}\.recovery\.json$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Only an unchanged recovery file in the current user's IslandTaskbar recovery directory is accepted.");
        return path;
    }

    private static void ValidateDirectory(bool create)
    {
        var directory = new DirectoryInfo(Root);
        if (!directory.Exists && create)
        {
            var security = new DirectorySecurity();
            var sid = CurrentSid();
            security.SetOwner(sid);
            security.SetAccessRuleProtection(true, false);
            foreach (var principal in new[] { sid, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                security.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directory.Create(security);
        }
        directory.Refresh();
        if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The private recovery directory is missing or is a reparse point.");
        ValidateAcl(directory.GetAccessControl());
    }

    private static void ValidateAcl(FileSystemSecurity security)
    {
        var sid = CurrentSid();
        if (!sid.Equals(security.GetOwner(typeof(SecurityIdentifier)))) throw new IOException("Recovery data owner does not match this Windows user.");
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && !rule.IdentityReference.Equals(sid) && rule.IdentityReference.Value != "S-1-5-18")
                throw new IOException("Recovery data ACL is not private to the current user and SYSTEM.");
    }

    private static void Write(TaskbarRecoveryRecord record, bool createNew)
    {
        ValidateDirectory(create: true);
        string path = PathFor(record.Snapshot), temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(record);
        byte[] ciphertext;
        try { ciphertext = Protect(plaintext, decrypt: false); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, "DPAPI.CurrentUser", Convert.ToBase64String(ciphertext)));
        try
        {
            if (File.Exists(path))
            {
                if (createNew) throw new IOException("An unresolved recovery record already exists; it was not overwritten.");
                _ = Read(path); // Refuse a substituted, insecure, corrupt or linked existing target.
            }
            else if (!createNew) throw new FileNotFoundException("Recovery record disappeared before its completion could be committed.", path);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            if (createNew) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static unsafe byte[] Protect(byte[] bytes, bool decrypt)
    {
        fixed (byte* inputBytes = bytes)
        fixed (byte* entropyBytes = Entropy)
        fixed (char* description = "IslandTaskbar exact recovery")
        {
            CRYPT_INTEGER_BLOB input = new() { cbData = (uint)bytes.Length, pbData = inputBytes };
            CRYPT_INTEGER_BLOB entropy = new() { cbData = (uint)Entropy.Length, pbData = entropyBytes };
            CRYPT_INTEGER_BLOB output = default;
            // Flag 1 is CRYPTPROTECT_UI_FORBIDDEN. Do not use machine-wide DPAPI protection.
            bool succeeded = decrypt
                ? PInvoke.CryptUnprotectData(&input, null, &entropy, null, null, 1, &output)
                : PInvoke.CryptProtectData(&input, description, &entropy, null, null, 1, &output);
            if (!succeeded) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Current-user DPAPI authentication/protection failed.");
            try
            {
                byte[] result = new byte[checked((int)output.cbData)];
                Marshal.Copy((nint)output.pbData, result, 0, result.Length);
                return result;
            }
            finally
            {
                if (decrypt) CryptographicOperations.ZeroMemory(new Span<byte>(output.pbData, checked((int)output.cbData)));
                PInvoke.LocalFree((HLOCAL)(nint)output.pbData);
            }
        }
    }
}
