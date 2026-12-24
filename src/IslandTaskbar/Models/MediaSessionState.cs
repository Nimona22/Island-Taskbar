using System;
using System.IO;
using System.Security.Cryptography;

namespace IslandTaskbar.Models
{
    internal enum MediaPlaybackState { Unknown, Playing, Paused, Stopped, Closed, Ended }
    internal enum MediaCommand { TogglePlayback, Previous, Next }
    internal enum MediaCommandResult { Success, Unsupported, Unavailable, Failed }

    /// <summary>Bounded track title, artist, and optional artwork payload for an active GSMTC session (US-022).</summary>
    internal sealed record MediaTrackMetadata(
        string? Title,
        string? Artist,
        ReadOnlyMemory<byte> ThumbnailBytes = default,
        string? ThumbnailKey = null)
    {
        internal static MediaTrackMetadata Empty { get; } = new(null, null);

        internal static MediaTrackMetadata Create(string? title, string? artist, byte[]? thumbnailBytes)
        {
            string? cleanTitle = Normalize(title);
            string? cleanArtist = Normalize(artist);
            if (thumbnailBytes is null || thumbnailBytes.Length == 0)
            {
                return cleanTitle is null && cleanArtist is null
                    ? Empty
                    : new MediaTrackMetadata(cleanTitle, cleanArtist);
            }

            string key = Convert.ToHexString(SHA256.HashData(thumbnailBytes));
            return new MediaTrackMetadata(cleanTitle, cleanArtist, thumbnailBytes, key);
        }

        internal static string ResolveDisplayTitle(MediaPlaybackSnapshot snapshot)
        {
            if (snapshot.Session is null)
            {
                return snapshot.IsDismissalPending ? "Waiting for media" : "No active media";
            }

            if (Normalize(snapshot.Session.Metadata?.Title) is { } title)
            {
                return title;
            }

            return FormatAppTitle(snapshot.Session.AppId) ?? "Now playing";
        }

        internal static string ResolveDisplayArtist(MediaPlaybackSnapshot snapshot)
        {
            if (snapshot.Session is null)
            {
                return string.Empty;
            }

            return Normalize(snapshot.Session.Metadata?.Artist) ?? string.Empty;
        }

        private static string? FormatAppTitle(string? appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return null;
            string value = appId.Trim();
            int bangIndex = value.IndexOf('!');
            if (bangIndex >= 0)
            {
                string entry = value[(bangIndex + 1)..].Trim();
                if (!string.IsNullOrEmpty(entry) && !string.Equals(entry, "App", StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
                value = value[..bangIndex];
                int underscoreIndex = value.LastIndexOf('_');
                if (underscoreIndex > 0) value = value[..underscoreIndex];
            }

            if (value.Contains('\\') || value.Contains('/'))
            {
                value = Path.GetFileNameWithoutExtension(value);
            }
            else if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                value = value[..^4];
            }

            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static string? Normalize(string? value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        public bool Equals(MediaTrackMetadata? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other is null) return false;
            return string.Equals(Title, other.Title, StringComparison.Ordinal)
                && string.Equals(Artist, other.Artist, StringComparison.Ordinal)
                && string.Equals(ThumbnailKey, other.ThumbnailKey, StringComparison.Ordinal)
                && ThumbnailBytes.Length == other.ThumbnailBytes.Length;
        }

        public override int GetHashCode()
            => HashCode.Combine(Title, Artist, ThumbnailKey, ThumbnailBytes.Length);
    }

    /// <summary>Playback, command capabilities, and optional bounded track metadata (US-022).</summary>
    internal sealed record MediaSessionState(string Id, string AppId, MediaPlaybackState State,
        bool CanPlay, bool CanPause, bool CanToggle, bool CanPrevious, bool CanNext,
        MediaTrackMetadata? Metadata = null)
    {
        public string? SourceAppId => string.IsNullOrWhiteSpace(AppId) ? null : AppId;
        public bool IsPlaying => State == MediaPlaybackState.Playing;
        // Command capabilities can remain enabled after playback stops; they are not availability.
        public bool IsUsable => State is MediaPlaybackState.Playing or MediaPlaybackState.Paused;

        internal static MediaPlaybackState ResolvePlaybackState(MediaPlaybackState state,
            TimeSpan startTime, TimeSpan endTime, TimeSpan position)
        {
            // GSMTC has no Ended status. Use an explicit, known endpoint only when not playing.
            // Unknown/live durations and stale endpoints while playing must not dismiss the panel.
            return state == MediaPlaybackState.Paused && endTime > startTime && position >= endTime
                ? MediaPlaybackState.Ended : state;
        }
        public bool Supports(MediaCommand command) => command switch
        {
            MediaCommand.TogglePlayback => CanToggle || (IsPlaying ? CanPause : CanPlay),
            MediaCommand.Previous => CanPrevious,
            MediaCommand.Next => CanNext,
            _ => false
        };
    }

    internal sealed record MediaPlaybackSnapshot(MediaSessionState? Session, string? UnavailableReason,
        bool IsDismissalPending = false);
}
