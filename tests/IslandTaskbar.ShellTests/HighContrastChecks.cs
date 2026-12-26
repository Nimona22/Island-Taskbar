using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Services;
using IslandTaskbar.Models;
using IslandTaskbar.Presentation.Backdrops;

static class HighContrastChecks
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (bool initial in new[] { false, true })
        {
            var source = new Source { IsHighContrast = initial };
            var appearance = new Appearance();
            var queue = new Queue<Action>();
            var errors = new List<Exception>();
            using var coordinator = new HighContrastCoordinator(source, appearance,
                action => { queue.Enqueue(action); return true; }, errors.Add);
            coordinator.Start();
            check(appearance.High == (initial ? 1 : 0) && appearance.Normal == (initial ? 0 : 1),
                $"startup HC={initial} chooses appearance before normal backdrop initialization");
            for (int i = 0; i < 100; i++) source.Notify();
            check(queue.Count == 1, "repeated HC notifications enqueue one UI callback");
            queue.Dequeue()();
            int afterRepeated = initial ? 2 : 1;
            check(appearance.High + appearance.Normal == afterRepeated,
                initial ? "same-mode HC notification refreshes current system palette" : "identical normal state skips appearance churn");
            source.IsHighContrast = !initial; source.Notify();
            check(appearance.High + appearance.Normal == afterRepeated, "event callback never updates presentation before dispatch");
            queue.Dequeue()();
            check(appearance.High + appearance.Normal == afterRepeated + 1, "live HC transition applies on UI callback");
            source.IsHighContrast = initial; source.Notify(); queue.Dequeue()();
            check(appearance.High + appearance.Normal == afterRepeated + 2, "return transition restores original appearance");
            source.Notify(); coordinator.Dispose(); queue.Dequeue()(); source.Notify();
            check(appearance.High + appearance.Normal == afterRepeated + 2 && source.Disposed && appearance.Disposed && queue.Count == 0,
                "shutdown unsubscribes and suppresses pending appearance transition");
        }
        var resource = new Resource();
        int disconnects = 0;
        using (var lifetime = new BackdropLifetime<Resource>(_ => disconnects++))
        {
            try { lifetime.Connect(() => resource, _ => throw new InvalidOperationException("native setup fixture")); }
            catch (InvalidOperationException) { }
            check(resource.Disposals == 1 && disconnects == 1, "partial backdrop initialization disconnects and disposes native resource");
            lifetime.Dispose();
            check(resource.Disposals == 1, "failed backdrop setup is not disposed twice");
            var connected = new Resource();
            lifetime.Connect(() => connected, _ => { });
            lifetime.Dispose(); lifetime.Dispose();
            check(connected.Disposals == 1 && disconnects == 2, "successful backdrop lifetime detaches exactly once");
        }
        var broken = new Resource();
        using (var lifetime = new BackdropLifetime<Resource>(_ => throw new InvalidOperationException("detach fixture")))
        {
            lifetime.Connect(() => broken, _ => { });
            try { lifetime.Dispose(); } catch (InvalidOperationException) { }
            check(broken.Disposals == 1, "native detach failure still disposes controller");
        }

        var palette = new ContrastPalette<string>();
        string foreground = "normal-text", firstStop = "normal-stop-alpha20", secondStop = "normal-stop-alpha5";
        palette.Add(foreground, ContrastColorRole.Foreground, value => foreground = value);
        palette.Add(firstStop, ContrastColorRole.Background, value => firstStop = value);
        palette.Add(secondStop, ContrastColorRole.Background, value => secondStop = value);
        palette.Apply(role => "system-" + role);
        check(foreground == "system-Foreground" && firstStop == "system-Background" && secondStop == firstStop,
            "contrast palette maps text and every gradient stop to system roles");
        palette.Apply(role => "changed-" + role);
        check(foreground == "changed-Foreground", "contrast scheme change refreshes shared brush instances");
        palette.Restore(); palette.Restore();
        check(foreground == "normal-text" && firstStop == "normal-stop-alpha20" && secondStop == "normal-stop-alpha5",
            "disabling contrast restores exact normal text and translucent gradient values");
        var tokenDocument = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "DisplayTokens.xaml"));
        check(ContrastPalette<string>.Roles.Keys.All(key => tokenDocument.Root!.Elements().Any(element =>
            element.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value == key))),
            "every recolored resource key exists in actual product tokens");

        var roles = ContrastPalette<string>.Roles;
        var hoverKeys = new[] { "Surface.ControlHover", "Music.Control.Hover" };
        check(hoverKeys.All(key => roles[key] != ContrastColorRole.Background),
            "control hover and pressed interaction brushes do not resolve to opaque window background");
        check(hoverKeys.All(key => roles[key] == ContrastColorRole.Highlight) &&
            ContrastRoleMapping.SystemColor(ContrastColorRole.Highlight) == ContrastSystemColor.Highlight &&
            ContrastRoleMapping.SystemColor(ContrastColorRole.Highlight) != ContrastRoleMapping.SystemColor(ContrastColorRole.Background),
            "highlight contrast role maps to the highlight system-color slot distinct from the background slot");
        check(Enum.GetValues<ContrastColorRole>().Select(ContrastRoleMapping.SystemColor).Distinct().Count() ==
            Enum.GetValues<ContrastColorRole>().Length,
            "every contrast role maps to a distinct system color slot");
        check(roles.Where(entry => entry.Key.Contains("Hover", StringComparison.OrdinalIgnoreCase) ||
                entry.Key.Contains("Pressed", StringComparison.OrdinalIgnoreCase))
            .All(entry => entry.Value != ContrastColorRole.Background &&
                ContrastRoleMapping.SystemColor(entry.Value) != ContrastRoleMapping.SystemColor(ContrastColorRole.Background)),
            "future hover or pressed tokens cannot silently map back to the background role");
        var hoverPalette = new ContrastPalette<string>();
        string normalHover = "#1FFFFFFF";
        hoverPalette.Add(normalHover, roles["Music.Control.Hover"], value => normalHover = value);
        hoverPalette.Apply(role => "system-" + ContrastRoleMapping.SystemColor(role));
        check(normalHover == "system-Highlight" && normalHover != "system-Window",
            "hover interaction token recolors through its selected semantic contrast role");
        hoverPalette.Restore();
        check(normalHover == "#1FFFFFFF",
            "restoring normal mode preserves the original hover token value");
        string? TokenColor(string key) => tokenDocument.Root!.Elements()
            .Where(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value == key))
            .Select(element => element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Color")?.Value)
            .FirstOrDefault();
        check(TokenColor("Surface.ControlHover") == "#14FFFFFF" && TokenColor("Music.Control.Hover") == "#1FFFFFFF",
            "normal-mode interaction token colors are unchanged");

        var windowDocument = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "IslandWindow.xaml"));
        var hcAdjustments = windowDocument.Descendants()
            .Where(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "HighContrastAdjustment"))
            .ToList();
        var interactionWash = windowDocument.Descendants()
            .FirstOrDefault(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "InteractionWash"));
        check(interactionWash != null &&
            interactionWash.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "HighContrastAdjustment")?.Value == "None",
            "InteractionWash explicitly opts out of automatic High Contrast adjustment");
        check(hcAdjustments.Count == 1 && ReferenceEquals(hcAdjustments[0], interactionWash),
            "HighContrastAdjustment is applied only to the InteractionWash Border");
        string? StateWashOpacity(string stateName) => windowDocument.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "VisualState" &&
                element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == stateName))?
            .Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "Setter" &&
                element.Attributes().Any(attribute => attribute.Name.LocalName == "Target" && attribute.Value == "InteractionWash.Opacity"))?
            .Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Value")?.Value;
        check(StateWashOpacity("PointerOver") == "0.35" && StateWashOpacity("Pressed") == "0.65",
            "PointerOver and Pressed InteractionWash opacity setters retain 0.35 and 0.65");

        var latestSource = new Source();
        var latestAppearance = new Appearance();
        var concurrentQueue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using (var coordinator = new HighContrastCoordinator(latestSource, latestAppearance,
            action => { concurrentQueue.Enqueue(action); return true; }, _ => { }))
        {
            coordinator.Start();
            Parallel.For(0, 100, _ => latestSource.Notify());
            latestSource.IsHighContrast = true;
            check(concurrentQueue.Count == 1, "concurrent background HC notifications share one dispatcher request");
            concurrentQueue.TryDequeue(out var action); action!();
            check(latestAppearance.High == 1, "queued HC callback reads newest state rather than old event payload");
            coordinator.BackdropFailed(new InvalidOperationException("late acrylic target failure"));
            check(latestAppearance.Fallback == 1, "asynchronous target connection failure selects opaque fallback");
        }

        var rejected = new Source(); int attempts = 0;
        using (var coordinator = new HighContrastCoordinator(rejected, new Appearance(), _ => { attempts++; return false; }, _ => { }))
        {
            coordinator.Start(); rejected.Notify(); rejected.Notify();
            check(attempts == 2, "rejected UI dispatch does not latch pending contrast transition");
        }
        foreach (bool initial in new[] { false, true })
        {
            var source = new Source { IsHighContrast = initial };
            var appearance = new Appearance { Fail = true };
            var errors = new List<Exception>();
            var queue = new Queue<Action>();
            using var coordinator = new HighContrastCoordinator(source, appearance,
                action => { queue.Enqueue(action); return true; }, errors.Add);
            coordinator.Start();
            check(appearance.Fallback == 1 && errors.Count == 1, $"startup HC={initial} appearance failure uses opaque fallback");
            appearance.Fail = false;
            source.IsHighContrast = !initial; source.Notify(); queue.Dequeue()();
            check(appearance.High + appearance.Normal == 2, "appearance recovers on subsequent HC transition");
        }
        var liveSource = new Source();
        var liveAppearance = new Appearance();
        var liveQueue = new Queue<Action>();
        using (var coordinator = new HighContrastCoordinator(liveSource, liveAppearance,
            action => { liveQueue.Enqueue(action); return true; }, _ => { }))
        {
            coordinator.Start();
            liveSource.IsHighContrast = true; liveAppearance.Fail = true; liveSource.Notify(); liveQueue.Dequeue()();
            check(liveAppearance.Fallback == 1, "failed live HC activation installs fallback");
            liveSource.IsHighContrast = false; liveAppearance.Fail = false; liveSource.Notify(); liveQueue.Dequeue()();
            check(liveAppearance.Normal == 2, "disabling HC after failed live activation restores normal palette");
        }
        var faultySource = new Source { ReadFailure = true };
        var faultyAppearance = new Appearance { FailFallback = true, FailDispose = true };
        var failureQueue = new Queue<Action>();
        var reported = new List<Exception>();
        var faulty = new HighContrastCoordinator(faultySource, faultyAppearance,
            action => { failureQueue.Enqueue(action); return true; }, reported.Add);
        faulty.Start();
        check(reported.Count == 2 && faultyAppearance.Fallback == 1,
            "state-read and fallback errors are reported without escaping startup");
        faultySource.ReadFailure = false; faultyAppearance.FailFallback = false;
        faultySource.Notify(); failureQueue.Dequeue()();
        check(faultyAppearance.Normal == 1, "later event recovers when initial HC state could not be read");
        faulty.Dispose(); faulty.Dispose();
        check(faultySource.Disposed && faultyAppearance.Disposed && reported.Count == 3,
            "shutdown reports disposal failure and still detaches source exactly once");
        int cleanupCalls = 0, cleanupErrors = 0;
        BackdropCleanup.Run(_ => cleanupErrors++,
            () => { cleanupCalls++; throw new InvalidOperationException("brush close fixture"); },
            () => { cleanupCalls++; throw new InvalidOperationException("compositor close fixture"); },
            () => cleanupCalls++);
        check(cleanupCalls == 3 && cleanupErrors == 2,
            "brush and compositor close failures cannot skip remaining native backdrop cleanup");
    }
    private sealed class Source : IHighContrastSource
    {
        private bool _highContrast;
        internal bool ReadFailure;
        public bool IsHighContrast
        {
            get => ReadFailure ? throw new InvalidOperationException("state-read fixture") : _highContrast;
            set => _highContrast = value;
        }
        public event EventHandler? Changed;
        internal bool Disposed;
        internal void Notify() => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Disposed = true;
    }
    private sealed class Appearance : IIslandAppearance
    {
        internal int High, Normal, Fallback;
        internal bool Fail, Disposed, FailFallback, FailDispose;
        public void ApplyHighContrast() { High++; if (Fail) throw new InvalidOperationException("contrast fixture"); }
        public void ApplyNormal() { Normal++; if (Fail) throw new InvalidOperationException("backdrop fixture"); }
        public void UseOpaqueFallback() { Fallback++; if (FailFallback) throw new InvalidOperationException("fallback fixture"); }
        public void Dispose() { Disposed = true; if (FailDispose) throw new InvalidOperationException("dispose fixture"); }
    }
    private sealed class Resource : IDisposable
    {
        internal int Disposals;
        public void Dispose() => Disposals++;
    }
}
