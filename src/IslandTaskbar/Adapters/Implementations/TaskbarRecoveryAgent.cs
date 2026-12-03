using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations;

/// <summary>Starts the companion process and verifies its ready-before-hide protocol (US-003).</summary>
internal sealed class TaskbarRecoveryAgent(string helperPath) : ITaskbarRecoveryAgent
{
    public async Task<ITaskbarRecoveryLease> ArmAsync(TaskbarVisibilityState state, CancellationToken token)
    {
        if (!File.Exists(helperPath)) throw new FileNotFoundException("Recovery helper is missing; native taskbar takeover was refused.", helperPath);
        string pipeName = "IslandTaskbar.Recovery." + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Process? helper = null;
        Mutex? reservation = null;
        try
        {
            reservation = new Mutex(false, state.OwnershipReservation, out bool created);
            if (!created) throw new IOException("Another taskbar transaction still owns recovery protection; takeover was refused.");
            TaskbarRecoveryJournal.RefuseUnrecoveredNative(state);
            using var main = Process.GetCurrentProcess();
            var start = new ProcessStartInfo(helperPath) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--watch");
            start.ArgumentList.Add(pipeName);
            start.ArgumentList.Add(main.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(main.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            helper = Process.Start(start) ?? throw new IOException("Recovery helper could not be started.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
            var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            await writer.WriteLineAsync(JsonSerializer.Serialize(state).AsMemory(), deadline.Token).ConfigureAwait(false);
            string expected = "READY " + state.TransactionId.ToString("N") + " " + helper.Id;
            if (await reader.ReadLineAsync(deadline.Token).ConfigureAwait(false) != expected || helper.HasExited)
                throw new IOException("Recovery helper readiness could not be verified; no taskbar window was hidden.");
            return new Lease(helper, pipe, reader, writer, reservation);
        }
        catch
        {
            pipe.Dispose(); // EOF requests restoration; do not kill a potentially armed helper.
            helper?.Dispose();
            reservation?.Dispose();
            throw;
        }
    }

    private sealed class Lease : ITaskbarRecoveryLease
    {
        private readonly Process _helper;
        private readonly NamedPipeServerStream _pipe;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly Task _completion;
        private readonly Mutex _reservation;
        private bool _disposed;
        public Lease(Process helper, NamedPipeServerStream pipe, StreamReader reader, StreamWriter writer, Mutex reservation)
        {
            _helper = helper; _pipe = pipe; _reader = reader; _writer = writer;
            _reservation = reservation;
            _completion = helper.WaitForExitAsync();
        }
        public bool IsAlive => !_disposed && !_helper.HasExited && _pipe.IsConnected;
        public Task Completion => _completion;
        public async Task CompleteAsync(CancellationToken token)
        {
            await _writer.WriteLineAsync("RESTORE".AsMemory(), token).ConfigureAwait(false);
            string? response = await _reader.ReadLineAsync(token).ConfigureAwait(false);
            if (response != "RESTORED") throw new IOException("Recovery helper could not confirm original-state restoration: " + response);
            await _completion.WaitAsync(token).ConfigureAwait(false);
            if (_helper.ExitCode != 0) throw new IOException("Recovery helper exited with a restoration error.");
        }
        public ValueTask DisposeAsync()
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            // Closing the pipe also restores after a failed in-process rollback.
            try
            {
                try { _writer.Dispose(); }
                catch (IOException) { /* A dead helper's pipe cannot flush; state restoration is verified separately. */ }
                catch (ObjectDisposedException) { /* Pipe closure is idempotent. */ }
            }
            finally
            {
                _reader.Dispose(); _pipe.Dispose(); _helper.Dispose(); _reservation.Dispose();
            }
            return ValueTask.CompletedTask;
        }
    }
}
