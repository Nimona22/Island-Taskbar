using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;

static class WindowIconChecks
{
    public static void Run(Action<bool, string> check)
    {
        // 1. Class & host executable detection.
        check(WindowIconPixels.IsApplicationFrameWindow("ApplicationFrameWindow")
            && !WindowIconPixels.IsApplicationFrameWindow("Chrome_WidgetWin_1")
            && !WindowIconPixels.IsApplicationFrameWindow(null),
            "IsApplicationFrameWindow matches exact UWP frame class only");
        check(WindowIconPixels.IsApplicationFrameHostExecutable(@"C:\Windows\System32\ApplicationFrameHost.exe")
            && !WindowIconPixels.IsApplicationFrameHostExecutable(@"C:\Windows\System32\notepad.exe")
            && !WindowIconPixels.IsApplicationFrameHostExecutable(null),
            "IsApplicationFrameHostExecutable identifies ApplicationFrameHost.exe safely");

        // 2. 32x32 passthrough preserves explicit alpha and copies buffer defensively.
        byte[] exact = new byte[32 * 32 * 4];
        exact[0] = 10; exact[1] = 20; exact[2] = 30; exact[3] = 128;
        WindowIcon? normalizedExact = WindowIconPixels.NormalizeToIcon32(32, 32, exact);
        exact[0] = 255;
        check(normalizedExact is { Width: 32, Height: 32 }
            && normalizedExact.Pixels[0] == 10 && normalizedExact.Pixels[1] == 20
            && normalizedExact.Pixels[2] == 30 && normalizedExact.Pixels[3] == 128,
            "NormalizeToIcon32 copies 32x32 BGRA pixels defensively while preserving explicit alpha");

        // 3. Zero-alpha RGB recovery promotes visible legacy bitmaps to opaque alpha=255.
        byte[] legacyRgb = new byte[32 * 32 * 4];
        legacyRgb[0] = 200; legacyRgb[1] = 100; legacyRgb[2] = 50; legacyRgb[3] = 0;
        WindowIcon? recovered = WindowIconPixels.NormalizeToIcon32(32, 32, legacyRgb);
        check(recovered is not null && recovered.Pixels[3] == 255 && recovered.Pixels[0] == 200,
            "NormalizeToIcon32 promotes zero-alpha visible RGB bitmaps to alpha=255");

        // 4. All-zero transparent bitmap stays transparent.
        byte[] empty = new byte[32 * 32 * 4];
        WindowIcon? stillTransparent = WindowIconPixels.NormalizeToIcon32(32, 32, empty);
        check(stillTransparent is not null && stillTransparent.Pixels.All(b => b == 0),
            "NormalizeToIcon32 preserves completely empty transparent bitmaps");

        // 5. Resampling from 64x64 to 32x32 produces valid 32x32 BGRA output.
        byte[] large = new byte[64 * 64 * 4];
        for (int i = 0; i < large.Length; i += 4)
        {
            large[i] = 40; large[i + 1] = 120; large[i + 2] = 220; large[i + 3] = 255;
        }
        WindowIcon? downscaled = WindowIconPixels.NormalizeToIcon32(64, 64, large);
        check(downscaled is { Width: 32, Height: 32 }
            && downscaled.Pixels.Length == 32 * 32 * 4
            && downscaled.Pixels[0] == 40 && downscaled.Pixels[1] == 120
            && downscaled.Pixels[2] == 220 && downscaled.Pixels[3] == 255,
            "NormalizeToIcon32 resamples 64x64 BGRA bitmaps cleanly to 32x32");

        // 6. Invalid dimensions / truncated buffers return null safely.
        check(WindowIconPixels.NormalizeToIcon32(0, 32, exact) is null
            && WindowIconPixels.NormalizeToIcon32(32, -1, exact) is null
            && WindowIconPixels.NormalizeToIcon32(32, 32, new byte[16]) is null,
            "NormalizeToIcon32 rejects invalid dimensions and truncated buffers");

        // 7. Selection priority for ApplicationFrameWindow.
        var packagedIcon = new WindowIcon(32, 32, new byte[32 * 32 * 4]);
        var hwndIcon = new WindowIcon(32, 32, new byte[32 * 32 * 4]);
        var exeIcon = new WindowIcon(32, 32, new byte[32 * 32 * 4]);
        bool exeCalled = false;

        WindowIcon? uwpPrimary = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: true,
            hasChildProcess: true,
            aumid: "Example.App_123!App",
            executablePath: @"C:\Apps\Example.exe",
            _ => packagedIcon,
            () => hwndIcon,
            _ => { exeCalled = true; return exeIcon; });
        check(ReferenceEquals(uwpPrimary, packagedIcon) && !exeCalled,
            "ApplicationFrameWindow prefers packaged AUMID logo before HWND or executable icons");

        WindowIcon? uwpChildExe = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: true,
            hasChildProcess: true,
            aumid: "Example.App_123!App",
            executablePath: @"C:\Apps\RealChild.exe",
            _ => null,
            () => null,
            _ => { exeCalled = true; return exeIcon; });
        check(ReferenceEquals(uwpChildExe, exeIcon) && exeCalled,
            "ApplicationFrameWindow falls back to hosted child executable icon when AUMID and HWND icons are unavailable");

        exeCalled = false;
        WindowIcon? uwpNeverHost = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: true,
            hasChildProcess: true,
            aumid: null,
            executablePath: @"C:\Windows\System32\ApplicationFrameHost.exe",
            _ => null,
            () => null,
            _ => { exeCalled = true; return exeIcon; });
        check(uwpNeverHost is null && !exeCalled,
            "ApplicationFrameWindow never falls back to ApplicationFrameHost.exe executable icon");

        exeCalled = false;
        WindowIcon? uwpNoChild = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: true,
            hasChildProcess: false,
            aumid: null,
            executablePath: @"C:\Apps\Unknown.exe",
            _ => null,
            () => null,
            _ => { exeCalled = true; return exeIcon; });
        check(uwpNoChild is null && !exeCalled,
            "ApplicationFrameWindow without hosted child process skips executable fallback");

        // 8. Selection priority for standard Win32 / non-frame windows.
        WindowIcon? win32Primary = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: false,
            hasChildProcess: false,
            aumid: "Example.Packaged!App",
            executablePath: @"C:\Apps\Win32.exe",
            _ => packagedIcon,
            () => hwndIcon,
            _ => exeIcon);
        check(ReferenceEquals(win32Primary, hwndIcon),
            "standard window prefers HWND icon before AUMID or executable fallback");

        WindowIcon? win32PackagedFallback = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: false,
            hasChildProcess: false,
            aumid: "Example.Packaged!App",
            executablePath: @"C:\Apps\Win32.exe",
            _ => packagedIcon,
            () => null,
            _ => exeIcon);
        check(ReferenceEquals(win32PackagedFallback, packagedIcon),
            "standard packaged window falls back to AUMID logo when HWND icon is null");

        WindowIcon? win32ExeFallback = WindowIconPixels.SelectWindowIcon(
            isFrameWindow: false,
            hasChildProcess: false,
            aumid: null,
            executablePath: @"C:\Apps\Win32.exe",
            _ => packagedIcon,
            () => null,
            _ => exeIcon);
        check(ReferenceEquals(win32ExeFallback, exeIcon),
            "standard Win32 window falls back to executable icon when HWND icon is null");

        // 9. Shared host detection and WindowIconLoader collision prevention.
        check(WindowIconPixels.IsSharedHostExecutable(@"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe")
            && WindowIconPixels.IsSharedHostExecutable(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge_proxy.exe")
            && WindowIconPixels.IsSharedHostExecutable(@"C:\Windows\System32\cmd.exe")
            && WindowIconPixels.IsSharedHostExecutable(@"C:\Program Files\WSL\wslg.exe")
            && !WindowIconPixels.IsSharedHostExecutable(@"C:\Windows\System32\notepad.exe"),
            "IsSharedHostExecutable identifies browser proxy and generic shared launchers");

        check(WindowIconLoader.BuildCacheKey(@"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", null) is null
            && WindowIconLoader.BuildCacheKey(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge_proxy.exe", "") is null,
            "WindowIconLoader refuses to cache shared-host launchers by exe path alone");

        var iconA = new WindowIcon(32, 32, new byte[32 * 32 * 4]);
        var iconB = new WindowIcon(32, 32, new byte[32 * 32 * 4]);
        var loads = new List<(string Exe, string? Key)>();
        using var loader = new WindowIconLoader((exe, key) =>
        {
            lock (loads) loads.Add((exe, key));
            return key == "app-a" ? iconA : key == "app-b" ? iconB : exeIcon;
        });

        using var loadedA = new ManualResetEventSlim();
        using var loadedB = new ManualResetEventSlim();
        int eventCount = 0;
        loader.Changed += (_, _) =>
        {
            int count = Interlocked.Increment(ref eventCount);
            if (count == 1) loadedA.Set();
            else if (count == 2) loadedB.Set();
        };

        const string chromeProxy = @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe";
        check(loader.Get(chromeProxy, null) is null && loads.Count == 0,
            "WindowIconLoader skips shared-host fallback lookup when no appKey is provided");

        _ = loader.Get(chromeProxy, "app-a");
        check(loadedA.Wait(TimeSpan.FromSeconds(5)), "WindowIconLoader loads first shared-host appKey asynchronously");
        _ = loader.Get(chromeProxy, "app-b");
        check(loadedB.Wait(TimeSpan.FromSeconds(5)), "WindowIconLoader loads second shared-host appKey separately");

        check(ReferenceEquals(loader.Get(chromeProxy, "app-a"), iconA)
            && ReferenceEquals(loader.Get(chromeProxy, "app-b"), iconB)
            && !ReferenceEquals(iconA, iconB),
            "WindowIconLoader caches distinct icons per appKey for shared-host executables");
    }
}
