using IslandTaskbar.Adapters.Implementations;
using Windows.Win32;
using Windows.Win32.Foundation;

/// <summary>Test-only native observation boundary around explicitly titled WinForms surrogate windows.</summary>
internal sealed class SurrogateWindowHost : IDisposable
{
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Form[] _forms = [];
    public nint[] Handles { get; private set; } = [];
    public SurrogateWindowHost(params bool[] visible)
    {
        _thread = new Thread(() =>
        {
            try
            {
                _forms = visible.Select((show, index) => new SurrogateForm
                {
                    Text = Win32TaskbarVisibilityController.SurrogateTitlePrefix + Guid.NewGuid().ToString("N"),
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    FormBorderStyle = FormBorderStyle.FixedToolWindow,
                    Left = SystemInformation.VirtualScreen.Left - 400 - index * 100,
                    Top = SystemInformation.VirtualScreen.Top - 200, Width = 90, Height = 60
                }).ToArray();
                Handles = _forms.Select(form => form.Handle).ToArray();
                for (int i = 0; i < visible.Length; i++) if (visible[i]) _forms[i].Show();
                // Post readiness after the native message pump has started, even when every form is hidden.
                _forms[0].BeginInvoke(() => _ready.TrySetResult());
                Application.Run();
            }
            catch (Exception error) { _ready.TrySetException(error); }
            finally { foreach (var form in _forms) form.Dispose(); }
        }) { IsBackground = true, Name = "R1 surrogate taskbar windows" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    public bool Visible(int index) => PInvoke.IsWindowVisible((HWND)Handles[index]);
    public Action BlockPump()
    {
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        _forms[0].BeginInvoke(() => { reached.Set(); release.Wait(); });
        if (!reached.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Surrogate pump did not block.");
        return () => release.Set();
    }
    public unsafe bool HasProperty(string property, int index)
    {
        fixed (char* name = property) return PInvoke.GetProp((HWND)Handles[index], name) != default;
    }
    public void Destroy(int index) => _forms[0].Invoke(() => _forms[index].Dispose());
    public void Dispose()
    {
        if (_forms.Length > 0 && !_forms[0].IsDisposed) _forms[0].BeginInvoke(Application.ExitThread);
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private sealed class SurrogateForm : Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // Test-only Win32 boundary: TOOLWINDOW | NOACTIVATE. Never eligible for Island's window list.
                parameters.ExStyle |= 0x00000080 | 0x08000000;
                return parameters;
            }
        }
    }
}
