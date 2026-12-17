using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Event-driven GSMTC adapter with bounded, generation-guarded track metadata and artwork reads (US-022).</summary>
    internal sealed class WindowsMediaSessionService : IMediaSessionService
    {
        private sealed class TrackedSession
        {
            internal string Id { get; }
            internal GlobalSystemMediaTransportControlsSession Session { get; }
            internal MediaTrackMetadata Metadata { get; set; } = MediaTrackMetadata.Empty;
            internal long MetadataGeneration { get; set; }
            internal bool Removed { get; set; }

            internal TrackedSession(string id, GlobalSystemMediaTransportControlsSession session)
            {
                Id = id;
                Session = session;
            }
        }
        private const int MaxThumbnailBytes = 2 * 1024 * 1024;
        private readonly object _gate = new();
        private static readonly Guid IUnknownId = new("00000000-0000-0000-C000-000000000046");
        private const string CurrentSessionAlias = "$windows-current";
        private readonly List<TrackedSession> _tracked = new();
        private GlobalSystemMediaTransportControlsSessionManager? _manager;
        private IReadOnlyList<MediaSessionState> _sessions = Array.Empty<MediaSessionState>();
        private string? _currentSessionId;
        private string? _unavailableReason;
        private long _nextId;
        private bool _disposed;

        public event EventHandler? SessionsChanged;
        public IReadOnlyList<MediaSessionState> Sessions { get { lock (_gate) return _sessions; } }
        public string? CurrentSessionId { get { lock (_gate) return _currentSessionId; } }
        public string? UnavailableReason { get { lock (_gate) return _unavailableReason; } }

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            try
            {
                var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                    .AsTask(cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_disposed) return;
                    _manager = manager;
                    manager.SessionsChanged += OnSessionsChanged;
                    manager.CurrentSessionChanged += OnCurrentSessionChanged;
                }
                Refresh();
            }
            catch (Exception failure) when (IsMediaFailure(failure))
            {
                ReportFailure("Request GSMTC manager", failure);
                lock (_gate)
                {
                    if (_disposed) return;
                    _unavailableReason = "Windows media sessions are unavailable.";
                }
                SessionsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => Refresh();
        private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => Refresh();
        private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => Refresh();
        private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => Refresh();
        private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        {
            TrackedSession? target;
            lock (_gate)
            {
                if (_disposed || _manager is null) return;
                target = _tracked.FirstOrDefault(entry => SameSession(entry.Session, sender));
            }
            if (target is not null) RequestMetadataRefresh(target);
            else Refresh();
        }

        private void Refresh()
        {
            var addedSessions = new List<TrackedSession>();
            lock (_gate)
            {
                if (_disposed || _manager is null) return;
                try
                {
                    var available = _manager.GetSessions();
                    foreach (var removed in _tracked.Where(entry => !available.Any(session => SameSession(session, entry.Session))).ToArray())
                    {
                        Unsubscribe(removed);
                        _tracked.Remove(removed);
                    }
                    foreach (var session in available)
                    {
                        if (_tracked.Any(entry => SameSession(entry.Session, session))) continue;
                        var added = SubscribeSession(session);
                        _tracked.Add(added);
                        addedSessions.Add(added);
                    }
                    var states = new List<MediaSessionState>();
                    foreach (var entry in _tracked)
                    {
                        try { states.Add(ReadState(entry)); }
                        catch (Exception failure) when (IsMediaFailure(failure))
                        {
                            // A session may disappear between enumeration and its playback-info read.
                            ReportFailure("Read GSMTC playback state", failure);
                        }
                    }

                    var windowsCurrent = _manager.GetCurrentSession();
                    _currentSessionId = _tracked.FirstOrDefault(entry => SameSession(entry.Session, windowsCurrent))?.Id;
                    if (_currentSessionId is null && windowsCurrent is not null)
                    {
                        // A publisher match identifies the current session only when it is unambiguous.
                        var matches = states.Where(state => state.AppId == windowsCurrent.SourceAppUserModelId).ToArray();
                        if (matches.Length == 1)
                        {
                            _currentSessionId = matches[0].Id;
                        }
                        else
                        {
                            // GSMTC may expose distinct sessions from one publisher. When COM identity
                            // cannot match the current proxy, use that proxy directly as the current session.
                            try
                            {
                                var currentState = ReadState(new TrackedSession(CurrentSessionAlias, windowsCurrent));
                                states.Add(currentState);
                                _currentSessionId = currentState.Id;
                            }
                            catch (Exception failure) when (IsMediaFailure(failure))
                            {
                                // Keep valid states from GetSessions when the current proxy is transiently unavailable.
                                ReportFailure("Read GSMTC current-session playback state", failure);
                            }
                        }
                    }
                    _sessions = states.ToArray();
                    _unavailableReason = null;
                }
                catch (Exception failure) when (IsMediaFailure(failure))
                {
                    ReportFailure("Refresh GSMTC sessions", failure);
                    _sessions = Array.Empty<MediaSessionState>();
                    _currentSessionId = null;
                    _unavailableReason = "Windows media sessions are unavailable.";
                }
            }
            SessionsChanged?.Invoke(this, EventArgs.Empty);
            foreach (var added in addedSessions)
            {
                RequestMetadataRefresh(added);
            }
        }

        private TrackedSession SubscribeSession(GlobalSystemMediaTransportControlsSession session)
        {
            session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            var tracked = new TrackedSession((++_nextId).ToString(System.Globalization.CultureInfo.InvariantCulture), session);
            try
            {
                session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            }
            catch
            {
                // Do not retain a partially subscribed session; a later refresh can retry it.
                Unsubscribe(tracked);
                throw;
            }
            return tracked;
        }

        private void RequestMetadataRefresh(TrackedSession entry)
        {
            long generation;
            lock (_gate)
            {
                if (_disposed || entry.Removed) return;
                generation = ++entry.MetadataGeneration;
            }
            _ = FetchMetadataAsync(entry, generation);
        }

        private async Task FetchMetadataAsync(TrackedSession entry, long generation)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var properties = await entry.Session.TryGetMediaPropertiesAsync()
                    .AsTask(timeout.Token).ConfigureAwait(false);
                if (!IsCurrentGeneration(entry, generation)) return;

                string? title = properties?.Title;
                string? artist = properties?.Artist;
                byte[]? thumbnailBytes = null;

                if (properties?.Thumbnail is { } thumbnailRef)
                {
                    try
                    {
                        using var stream = await thumbnailRef.OpenReadAsync()
                            .AsTask(timeout.Token).ConfigureAwait(false);
                        if (!IsCurrentGeneration(entry, generation)) return;
                        thumbnailBytes = await ReadBoundedThumbnailAsync(stream, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception failure) when (IsMediaOrCancellationFailure(failure))
                    {
                        ReportFailure("Read GSMTC track thumbnail", failure);
                    }
                }

                if (!IsCurrentGeneration(entry, generation)) return;
                var metadata = MediaTrackMetadata.Create(title, artist, thumbnailBytes);
                bool updated = false;
                lock (_gate)
                {
                    if (_disposed || entry.Removed || entry.MetadataGeneration != generation) return;
                    if (!Equals(entry.Metadata, metadata))
                    {
                        entry.Metadata = metadata;
                        _sessions = _sessions
                            .Select(state => state.Id == entry.Id ? state with { Metadata = metadata } : state)
                            .ToArray();
                        updated = true;
                    }
                }
                if (updated) SessionsChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception failure) when (IsMediaOrCancellationFailure(failure))
            {
                ReportFailure("Read GSMTC media properties", failure);
            }
        }

        private bool IsCurrentGeneration(TrackedSession entry, long generation)
        {
            lock (_gate)
            {
                return !_disposed && !entry.Removed && entry.MetadataGeneration == generation;
            }
        }

        private static async Task<byte[]?> ReadBoundedThumbnailAsync(IRandomAccessStreamWithContentType stream, CancellationToken token)
        {
            if (stream.Size == 0 || stream.Size > MaxThumbnailBytes) return null;
            using var netStream = stream.AsStreamForRead();
            using var memory = new MemoryStream((int)Math.Min(stream.Size, MaxThumbnailBytes));
            byte[] buffer = new byte[16 * 1024];
            int total = 0;
            while (true)
            {
                int read = await netStream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                if (total > MaxThumbnailBytes) return null;
                memory.Write(buffer, 0, read);
            }
            return memory.Length > 0 ? memory.ToArray() : null;
        }

        private static bool SameSession(GlobalSystemMediaTransportControlsSession left,
            GlobalSystemMediaTransportControlsSession? right)
        {
            if (right is null) return false;
            // GetCurrentSession/GetSessions can project different managed wrappers for the same COM object.
            using var leftIdentity = ((WinRT.IWinRTObject)left).NativeObject.As<WinRT.Interop.IUnknownVftbl>(IUnknownId);
            using var rightIdentity = ((WinRT.IWinRTObject)right).NativeObject.As<WinRT.Interop.IUnknownVftbl>(IUnknownId);
            return leftIdentity.ThisPtr == rightIdentity.ThisPtr;
        }

        private static MediaSessionState ReadState(TrackedSession entry)
        {
            var info = entry.Session.GetPlaybackInfo();
            var controls = info.Controls;
            var state = info.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => MediaPlaybackState.Stopped,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => MediaPlaybackState.Closed,
                _ => MediaPlaybackState.Unknown
            };
            if (state == MediaPlaybackState.Paused)
            {
                try
                {
                    var timeline = entry.Session.GetTimelineProperties();
                    state = MediaSessionState.ResolvePlaybackState(state, timeline.StartTime, timeline.EndTime, timeline.Position);
                }
                catch (Exception failure) when (IsMediaFailure(failure))
                {
                    // Unsupported/missing timeline is not evidence of completion; retain a known pause.
                    ReportFailure("Read GSMTC completion timeline", failure);
                }
            }
            return new MediaSessionState(entry.Id, entry.Session.SourceAppUserModelId, state,
                controls.IsPlayEnabled, controls.IsPauseEnabled, controls.IsPlayPauseToggleEnabled,
                controls.IsPreviousEnabled, controls.IsNextEnabled, entry.Metadata);
        }

        public async Task<MediaCommandResult> ExecuteAsync(string id, MediaCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TrackedSession? target;
            lock (_gate)
            {
                if (_disposed) return MediaCommandResult.Unavailable;
                if (id == CurrentSessionAlias)
                {
                    var current = _manager?.GetCurrentSession();
                    target = current is null ? null : new TrackedSession(id, current);
                }
                else target = _tracked.FirstOrDefault(entry => entry.Id == id);
            }
            if (target is null)
            {
                return MediaCommandResult.Unavailable;
            }
            try
            {
                // Recheck capabilities on the captured session, without selecting a different one.
                var state = ReadState(target);
                cancellationToken.ThrowIfCancellationRequested();
                if (!state.IsUsable) return MediaCommandResult.Unavailable;
                if (!state.Supports(command)) return MediaCommandResult.Unsupported;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                timeout.Token.ThrowIfCancellationRequested();
                var operation = command switch
                {
                    MediaCommand.Previous => target.Session.TrySkipPreviousAsync(),
                    MediaCommand.Next => target.Session.TrySkipNextAsync(),
                    _ when state.CanToggle => target.Session.TryTogglePlayPauseAsync(),
                    _ when state.IsPlaying => target.Session.TryPauseAsync(),
                    _ => target.Session.TryPlayAsync()
                };
                bool accepted = await operation.AsTask(timeout.Token).ConfigureAwait(false);
                Refresh();
                return accepted ? MediaCommandResult.Success : MediaCommandResult.Failed;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Debug.WriteLine("GSMTC command timed out; awaiting real session state.");
                return MediaCommandResult.Failed;
            }
            catch (Exception failure) when (IsMediaFailure(failure))
            {
                ReportFailure("Execute GSMTC command", failure);
                Refresh();
                return MediaCommandResult.Unavailable;
            }
        }

        private static bool IsMediaFailure(Exception failure) => failure is COMException
            or UnauthorizedAccessException or InvalidOperationException;
        private static bool IsMediaOrCancellationFailure(Exception failure) =>
            IsMediaFailure(failure) || failure is OperationCanceledException;
        private static void ReportFailure(string operation, Exception failure) =>
            Debug.WriteLine($"{operation}: {failure.GetType().Name} (0x{failure.HResult:X8}).");

        private void Unsubscribe(TrackedSession entry)
        {
            entry.Removed = true;
            entry.MetadataGeneration++;
            try { entry.Session.PlaybackInfoChanged -= OnPlaybackInfoChanged; }
            catch (Exception failure) when (IsMediaFailure(failure)) { ReportFailure("Unsubscribe GSMTC session", failure); }
            try { entry.Session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged; }
            catch (Exception failure) when (IsMediaFailure(failure)) { ReportFailure("Unsubscribe GSMTC timeline", failure); }
            try { entry.Session.MediaPropertiesChanged -= OnMediaPropertiesChanged; }
            catch (Exception failure) when (IsMediaFailure(failure)) { ReportFailure("Unsubscribe GSMTC media properties", failure); }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_manager is not null)
                {
                    _manager.SessionsChanged -= OnSessionsChanged;
                    _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                    _manager = null;
                }
                foreach (var entry in _tracked) Unsubscribe(entry);
                _tracked.Clear();
                _sessions = Array.Empty<MediaSessionState>();
                _currentSessionId = null;
            }
        }
    }
}
