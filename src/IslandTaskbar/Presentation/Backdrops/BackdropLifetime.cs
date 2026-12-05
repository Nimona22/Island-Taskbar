using System;

namespace IslandTaskbar.Presentation.Backdrops
{
    internal static class BackdropCleanup
    {
        internal static void Run(Action<Exception> report, params Action[] cleanup)
        {
            foreach (var action in cleanup)
            {
                try { action(); }
                catch (Exception error)
                {
                    try { report(error); }
                    catch (Exception reportError) { System.Diagnostics.Trace.TraceError($"Backdrop cleanup reporting failed: {reportError}; original: {error}"); }
                }
            }
        }
    }

    /// <summary>Releases partial backdrop initialization as well as successfully connected targets.</summary>
    internal sealed class BackdropLifetime<T> : IDisposable where T : class, IDisposable
    {
        private T? _resource;
        private readonly Action<T>? _disconnect;
        internal BackdropLifetime(Action<T>? disconnect = null) => _disconnect = disconnect;
        internal void Connect(Func<T> create, Action<T> configure)
        {
            Dispose();
            var resource = create();
            try { configure(resource); _resource = resource; }
            catch
            {
                try { _disconnect?.Invoke(resource); }
                finally { resource.Dispose(); }
                throw;
            }
        }
        public void Dispose()
        {
            T? resource = _resource;
            _resource = null;
            if (resource is null) return;
            try { _disconnect?.Invoke(resource); }
            finally { resource.Dispose(); }
        }
    }
}
