using IslandTaskbar.Models;
using IslandTaskbar.ViewModels;

static class MusicModeChecks
{
    public static void Run(Action<bool, string> check)
    {
        var island = new IslandViewModel();
        check(island.Mode == IslandMode.Idle, "IslandViewModel starts in Idle");

        island.UpdateMedia("chrome-session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Music, "new playing media session opens Music Mode");

        island.Collapse();
        check(island.Mode == IslandMode.Idle, "Collapse returns Music Mode to Idle");

        island.UpdateMedia("chrome-session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Idle,
            "unchanged playing session does not re-open Music Mode after Collapse");

        island.UpdateMedia("chrome-session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Idle,
            "repeated sync of same playing session keeps IslandViewModel in Idle");

        island.UpdateMedia("chrome-session-1", playing: false, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Idle,
            "pausing the collapsed session keeps IslandViewModel in Idle");

        island.UpdateMedia("chrome-session-1", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Music,
            "paused-to-playing transition on the same session re-opens Music Mode");

        island.Collapse();
        check(island.Mode == IslandMode.Idle, "Collapse returns resumed Music Mode to Idle");

        island.UpdateMedia("chrome-session-2", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Music,
            "new session ID re-opens Music Mode after Collapse");

        island.Collapse();
        island.UpdateMedia("chrome-session-2", playing: false, hasSession: true, dismissalPending: false);
        island.UpdateMedia("chrome-session-3", playing: false, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Music,
            "new session ID with an active session opens Music Mode");

        island.Collapse();
        island.UpdateMedia("chrome-session-3", playing: false, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Idle,
            "unchanged paused session does not re-open Music Mode after Collapse");

        island.UpdateMedia(null, playing: false, hasSession: false, dismissalPending: false);
        check(island.Mode == IslandMode.Idle,
            "session removal keeps IslandViewModel in Idle");

        island.UpdateMedia("chrome-session-3", playing: true, hasSession: true, dismissalPending: false);
        check(island.Mode == IslandMode.Music,
            "returning session after session removal re-opens Music Mode");
    }
}
