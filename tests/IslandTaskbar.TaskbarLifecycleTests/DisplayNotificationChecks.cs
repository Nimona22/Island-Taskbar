using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

static class DisplayNotificationChecks
{
    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new SurrogateForm();
                nint handle = window.Handle; // Private, never-shown surrogate; no shell or display changes.
                var source = new Win32DisplayChangeSource(handle);
                int refreshes = 0;
                var queue = new Queue<Action>();
                using var coordinator = new DisplayRefreshCoordinator(source,
                    action => { queue.Enqueue(action); return true; }, () => refreshes++);
                unsafe void Send(uint message)
                {
                    RECT suggested = new() { left = 0, top = 0, right = 460, bottom = 200 };
                    var result = PInvoke.SendMessageTimeout((HWND)handle, message,
                        message == PInvoke.WM_DPICHANGED ? (WPARAM)(nuint)(96 | (96 << 16)) : default,
                        message == PInvoke.WM_DPICHANGED ? (LPARAM)(nint)(&suggested) : default,
                        SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 1000, out _);
                    if (result == 0) throw new Exception("Surrogate message delivery failed.");
                }
                foreach (uint message in new[] { PInvoke.WM_DISPLAYCHANGE, PInvoke.WM_DPICHANGED, PInvoke.WM_SETTINGCHANGE })
                {
                    for (int i = 0; i < 100; i++) Send(message);
                    if (queue.Count != 1) throw new Exception("Notification burst was not coalesced.");
                    queue.Dequeue()();
                    Console.WriteLine($"PASS: native message 0x{message:X} reaches one coalesced surrogate refresh");
                }
                coordinator.Dispose();
                Send(PInvoke.WM_DISPLAYCHANGE);
                if (queue.Count != 0 || refreshes != 3) throw new Exception("Disposed source still delivers notifications.");
                Console.WriteLine("PASS: native display source detaches on dispose");
                foreach (bool disposeFirst in new[] { true, false })
                {
                    using var first = new Win32DisplayChangeSource(handle);
                    using var second = new Win32DisplayChangeSource(handle);
                    int firstChanges = 0, secondChanges = 0;
                    first.Changed += (_, _) => firstChanges++;
                    second.Changed += (_, _) => secondChanges++;
                    Send(PInvoke.WM_SETTINGCHANGE);
                    if (firstChanges != 1 || secondChanges != 1)
                        throw new Exception("Observers sharing one HWND must both receive settings notifications.");
                    Console.WriteLine("PASS: two display observers coexist on one surrogate HWND");
                    if (disposeFirst) first.Dispose(); else second.Dispose();
                    Send(PInvoke.WM_SETTINGCHANGE);
                    if (firstChanges != (disposeFirst ? 1 : 2) || secondChanges != (disposeFirst ? 2 : 1))
                        throw new Exception("Detaching one observer must preserve the other observer.");
                    Console.WriteLine("PASS: either display observer can detach without removing its peer");
                    if (disposeFirst) second.Dispose(); else first.Dispose();
                    Send(PInvoke.WM_SETTINGCHANGE);
                    if (firstChanges != (disposeFirst ? 1 : 2) || secondChanges != (disposeFirst ? 2 : 1))
                        throw new Exception("Disposed observers must not receive further notifications.");
                    Console.WriteLine("PASS: both display observers detach independently and idempotently");
                }
                var destroyed = new Win32DisplayChangeSource(handle);
                var destroyedPeer = new Win32DisplayChangeSource(handle);
                window.Dispose();
                destroyed.Dispose();
                destroyedPeer.Dispose();
                Console.WriteLine("PASS: native display source releases on HWND destruction");
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15))) throw new Exception("Display surrogate timed out.");
        if (failure is not null) throw new Exception("Display surrogate failed.", failure);
    }
    private sealed class SurrogateForm : Form
    {
        protected override void WndProc(ref Message message)
        {
            // Synthetic DPI delivery exercises the observer only; WinForms must not apply
            // the intentionally absent suggested rectangle or change any desktop settings.
            if (message.Msg == PInvoke.WM_DPICHANGED) { message.Result = 0; return; }
            base.WndProc(ref message);
        }
    }
}
