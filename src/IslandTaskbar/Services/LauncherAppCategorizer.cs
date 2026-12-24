using System;
using System.IO;
using System.Text;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    internal enum LauncherCategory
    {
        All,
        MostUsed,
        Browsers,
        Tools,
        Entertainment,
        Productivity,
        System
    }

    /// <summary>Deterministic local categorizer for installed Start Menu applications.</summary>
    internal static class LauncherAppCategorizer
    {
        internal static readonly LauncherCategory[] SpecificCategories =
        {
            LauncherCategory.Browsers,
            LauncherCategory.Tools,
            LauncherCategory.Entertainment,
            LauncherCategory.Productivity,
            LauncherCategory.System
        };

        private static readonly string[] BrowserKeywords =
        {
            "chrome", "google chrome", "edge", "microsoft edge", "firefox", "mozilla firefox",
            "brave", "opera", "vivaldi", "arc", "chromium", "tor browser", "waterfox",
            "librewolf", "zen browser", "safari", "browser", "msedge", "comet"
        };

        private static readonly string[] SystemFolderKeywords =
        {
            "system tools", "administrative tools", "windows tools", "windows system",
            "windows powershell", "accessibility", "system"
        };

        private static readonly string[] SystemKeywords =
        {
            "powershell", "command prompt", "cmd", "terminal", "windows terminal", "wt",
            "control panel", "task manager", "taskmgr", "registry editor", "regedit",
            "device manager", "disk cleanup", "disk management", "computer management",
            "event viewer", "services", "resource monitor", "performance monitor",
            "system information", "msinfo32", "system configuration", "msconfig",
            "windows security", "defender", "settings", "remote desktop", "mstsc",
            "hyper v", "wsl", "narrator", "magnifier", "on screen keyboard", "osk",
            "speech recognition", "run", "character map", "charmap", "recovery drive",
            "defragment", "component services", "odbc", "iscsi", "mmc"
        };

        private static readonly string[] EntertainmentFolderKeywords =
        {
            "games", "gaming", "xbox", "steam", "epic games", "entertainment", "media"
        };

        private static readonly string[] EntertainmentKeywords =
        {
            "spotify", "vlc", "music", "media player", "movies", "film", "netflix",
            "youtube", "twitch", "steam", "epic games", "xbox", "battle net", "battlenet",
            "gog galaxy", "ea app", "ubisoft", "discord", "itunes", "plex", "obs",
            "obs studio", "audacity", "potplayer", "mpv", "foobar2000", "foobar",
            "tidal", "deezer", "soundcloud", "disney", "prime video", "hulu",
            "crunchyroll", "games", "gaming", "video", "cinema", "radio", "photos",
            "blender", "gimp", "davinci", "kodi", "winamp", "groove"
        };

        private static readonly string[] ProductivityFolderKeywords =
        {
            "microsoft office", "office", "libreoffice", "openoffice", "productivity",
            "visual studio", "jetbrains"
        };

        private static readonly string[] ProductivityKeywords =
        {
            "word", "winword", "excel", "powerpoint", "powerpnt", "outlook", "onenote",
            "teams", "slack", "zoom", "notion", "obsidian", "evernote", "to do", "todo",
            "calendar", "mail", "thunderbird", "libreoffice", "openoffice", "acrobat",
            "pdf", "foxit", "skype", "webex", "figma", "canva", "miro", "trello",
            "asana", "linear", "jira", "postman", "visual studio", "vs code", "vscode",
            "code", "rider", "intellij", "pycharm", "webstorm", "clion", "goland",
            "datagrip", "android studio", "cursor", "zed", "sublime", "notepad",
            "typora", "logseq", "bear", "craft", "docs", "sheets", "slides",
            "dropbox", "onedrive", "google drive", "icloud", "sticky notes", "journal",
            "writer", "impress", "draw", "wordpad", "office"
        };

        private static readonly string[] ToolsFolderKeywords =
        {
            "accessories", "utilities", "tools", "7 zip", "winrar", "powertoys", "git",
            "sysinternals"
        };

        private static readonly string[] ToolsKeywords =
        {
            "7 zip", "7zfm", "winrar", "peazip", "everything", "powertoys", "autohotkey",
            "git", "docker", "putty", "winscp", "wireshark", "fiddler", "treesize",
            "wiztree", "rufus", "balena", "etcher", "handbrake", "ffmpeg", "sharex",
            "greenshot", "snipping tool", "snipping", "calculator", "calc", "paint",
            "mspaint", "explorer", "file explorer", "cpuz", "hwinfo", "afterburner",
            "crystaldisk", "sysinternals", "procmon", "procexp", "hex", "archive",
            "compression", "benchmark", "diagnostic", "nvidia", "amd", "intel",
            "logitech", "razer", "corsair", "realtek", "tool", "utility", "utilities"
        };

        internal static string GetDisplayName(LauncherCategory category) => category switch
        {
            LauncherCategory.All => "All",
            LauncherCategory.MostUsed => "Most used",
            LauncherCategory.Browsers => "Browsers",
            LauncherCategory.Tools => "Tools",
            LauncherCategory.Entertainment => "Entertainment",
            LauncherCategory.Productivity => "Productivity",
            LauncherCategory.System => "System",
            _ => "All"
        };

        internal static string GetSectionHeader(LauncherCategory category) => category switch
        {
            LauncherCategory.All => "All apps",
            _ => GetDisplayName(category)
        };

        internal static LauncherCategory Categorize(InstalledAppCandidate app)
        {
            if (app is null) return LauncherCategory.Tools;

            string folderText = Normalize(ExtractSubfolderText(app.ShortcutPath));
            string appText = Normalize(BuildAppText(app));

            if (MatchesAny(appText, BrowserKeywords) || MatchesAny(folderText, BrowserKeywords))
                return LauncherCategory.Browsers;

            if (MatchesAny(appText, SystemKeywords))
                return LauncherCategory.System;

            if (MatchesAny(appText, EntertainmentKeywords))
                return LauncherCategory.Entertainment;

            if (MatchesAny(appText, ProductivityKeywords))
                return LauncherCategory.Productivity;

            if (MatchesAny(appText, ToolsKeywords))
                return LauncherCategory.Tools;

            if (MatchesAny(folderText, SystemFolderKeywords))
                return LauncherCategory.System;

            if (MatchesAny(folderText, EntertainmentFolderKeywords))
                return LauncherCategory.Entertainment;

            if (MatchesAny(folderText, ProductivityFolderKeywords))
                return LauncherCategory.Productivity;

            if (MatchesAny(folderText, ToolsFolderKeywords))
                return LauncherCategory.Tools;

            return LauncherCategory.Tools;
        }

        private static string BuildAppText(InstalledAppCandidate app)
        {
            string executable = "";
            if (app.LaunchReference.Kind is LaunchReferenceKind.Executable or LaunchReferenceKind.Shortcut
                && !string.IsNullOrWhiteSpace(app.LaunchReference.Value))
            {
                try { executable = Path.GetFileNameWithoutExtension(app.LaunchReference.Value); }
                catch (ArgumentException) { executable = ""; }
            }
            else if (!string.IsNullOrWhiteSpace(app.LaunchReference.Value))
            {
                executable = app.LaunchReference.Value;
            }
            return string.Concat(app.DisplayName, " ", executable);
        }

        private static string ExtractSubfolderText(string shortcutPath)
        {
            if (string.IsNullOrWhiteSpace(shortcutPath)) return "";
            string? directory;
            try { directory = Path.GetDirectoryName(shortcutPath); }
            catch (ArgumentException) { return ""; }
            if (string.IsNullOrWhiteSpace(directory)) return "";

            string[] segments = directory.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = segments.Length - 1; i >= 0; i--)
            {
                if (string.Equals(segments[i], "Programs", StringComparison.OrdinalIgnoreCase))
                {
                    return i + 1 < segments.Length
                        ? string.Join(" ", segments, i + 1, segments.Length - i - 1)
                        : "";
                }
            }
            return segments.Length > 0 ? segments[^1] : "";
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var builder = new StringBuilder(value.Length + 2);
            builder.Append(' ');
            bool lastWasSpace = true;
            foreach (char ch in value)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    builder.Append(char.ToLowerInvariant(ch));
                    lastWasSpace = false;
                }
                else if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
            }
            if (!lastWasSpace) builder.Append(' ');
            return builder.ToString();
        }

        private static bool MatchesAny(string normalizedText, string[] keywords)
        {
            if (normalizedText.Length == 0) return false;
            foreach (string keyword in keywords)
            {
                if (normalizedText.Contains(" " + keyword + " ", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
