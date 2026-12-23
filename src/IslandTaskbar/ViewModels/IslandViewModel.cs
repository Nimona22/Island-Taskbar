using System.ComponentModel;
using IslandTaskbar.Models;

namespace IslandTaskbar.ViewModels
{
    internal sealed class IslandViewModel : INotifyPropertyChanged
    {
        private IslandMode _mode;
        private string? _lastSessionId;
        private bool _lastPlaying;
        public event PropertyChangedEventHandler? PropertyChanged;
        public IslandMode Mode => _mode;
        public void OpenTaskbar() => SetMode(IslandMode.Taskbar);
        public void OpenControlCenter() => SetMode(IslandMode.ControlCenter);
        public void OpenNotifications() => SetMode(IslandMode.Notifications);
        public void OpenLauncher() => SetMode(IslandMode.Launcher);
        public void OpenMusic(bool hasSession) { if (hasSession) SetMode(IslandMode.Music); }
        public void ShowStatus() { if (_mode == IslandMode.Idle) SetMode(IslandMode.Status); }
        public void DismissStatus() { if (_mode == IslandMode.Status) SetMode(IslandMode.Idle); }
        public void Collapse() => SetMode(IslandMode.Idle);

        public void UpdateMedia(string? id, bool playing, bool hasSession, bool dismissalPending)
        {
            // Explicit Taskbar, Control Center, Notifications, or Launcher Mode wins over automatic
            // playback/dismissal, while tracking the latest session so closing it does not immediately
            // reopen Music Mode.
            if (_mode is IslandMode.Taskbar or IslandMode.ControlCenter or IslandMode.Notifications or IslandMode.Launcher)
            {
                _lastSessionId = id;
                _lastPlaying = playing;
                return;
            }
            if (_mode == IslandMode.Status)
            {
                // A genuine new media session or playback start supersedes the transient status pill;
                // benign/no-session media sync must not cut the temporary surface short.
                if (hasSession && (_lastSessionId != id || (!_lastPlaying && playing)))
                    SetMode(IslandMode.Music);
                _lastSessionId = id;
                _lastPlaying = playing;
                return;
            }
            if (!hasSession && !dismissalPending) SetMode(IslandMode.Idle);
            else if (hasSession && (_lastSessionId != id || (!_lastPlaying && playing)))
                SetMode(IslandMode.Music);
            _lastSessionId = id;
            _lastPlaying = playing;
        }

        private void SetMode(IslandMode mode)
        {
            if (_mode == mode) return;
            _mode = mode;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Mode)));
        }
    }
}
