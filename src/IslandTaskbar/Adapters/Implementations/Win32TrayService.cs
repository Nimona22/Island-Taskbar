using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Zero-injection Windows 11 system tray adapter (US-019, D-018).
    /// Runs all CsWin32 UIA COM calls on a single serialized MTA worker thread against the
    /// DesktopWindowContentBridge child HWNDs of Shell_TrayWnd and TopLevelWindowForOverflowXamlIsland.
    /// </summary>
    internal sealed unsafe class Win32TrayService : ITrayService
    {
        private const string ShellTrayClass = "Shell_TrayWnd";
        private const string OverflowXamlClass = "TopLevelWindowForOverflowXamlIsland";
        private const string XamlBridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";
        private const string NotifyItemAutomationId = "NotifyItemIcon";
        private const string SystemTrayAutomationId = "SystemTrayIcon";
        private const string NotifyIconSettingsSubKey = @"Control Panel\NotifyIconSettings";
        private const int MaxWalkDepth = 12;

        private readonly object _workerGate = new();
        private readonly object _iconCacheGate = new();
        private readonly Dictionary<string, byte[]?> _exeIconPngCache = new(StringComparer.OrdinalIgnoreCase);
        private BlockingCollection<Action<nint>>? _queue;
        private Thread? _worker;
        private int _disposed;

        public Task<TraySnapshot> RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RunOnWorkerAsync(uiaPtr =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                IUIAutomation* uia = (IUIAutomation*)uiaPtr;
                if (uia is null)
                    return TraySnapshot.Unavailable("Windows UI Automation is unavailable.");
                return ReadSnapshot(uia);
            }, cancellationToken);
        }

        public Task<bool> InvokeItemAsync(string itemId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(itemId)) return Task.FromResult(false);
            return RunOnWorkerAsync(uiaPtr =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                IUIAutomation* uia = (IUIAutomation*)uiaPtr;
                if (uia is null) return false;
                return InvokeLiveItem(uia, itemId);
            }, cancellationToken);
        }

        public Task<bool> OpenWindowsOverflowAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RunOnWorkerAsync(uiaPtr =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                IUIAutomation* uia = (IUIAutomation*)uiaPtr;
                if (uia is null) return false;
                return InvokeOverflowChevron(uia);
            }, cancellationToken);
        }

        private Task<T> RunOnWorkerAsync<T>(Func<nint, T> work, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(Win32TrayService));

            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration registration = default;
            if (cancellationToken.CanBeCanceled)
                registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));

            try
            {
                lock (_workerGate)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                        throw new ObjectDisposedException(nameof(Win32TrayService));
                    BlockingCollection<Action<nint>> queue = EnsureWorkerLocked();
                    queue.Add(uiaPtr =>
                    {
                        try
                        {
                            if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                            {
                                completion.TrySetCanceled(cancellationToken);
                                return;
                            }
                            completion.TrySetResult(work(uiaPtr));
                        }
                        catch (OperationCanceledException)
                        {
                            completion.TrySetCanceled(cancellationToken);
                        }
                        catch (Exception failure)
                        {
                            completion.TrySetException(failure);
                        }
                        finally
                        {
                            registration.Dispose();
                        }
                    });
                }
            }
            catch (InvalidOperationException)
            {
                registration.Dispose();
                throw new ObjectDisposedException(nameof(Win32TrayService));
            }
            catch
            {
                registration.Dispose();
                throw;
            }

            return completion.Task;
        }

        private BlockingCollection<Action<nint>> EnsureWorkerLocked()
        {
            if (_queue is not null) return _queue;
            var queue = new BlockingCollection<Action<nint>>();
            var worker = new Thread(() => RunWorker(queue))
            {
                Name = "IslandTaskbar.TrayUiaWorker",
                IsBackground = true
            };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
            _queue = queue;
            _worker = worker;
            return queue;
        }

        private void RunWorker(BlockingCollection<Action<nint>> queue)
        {
            bool comInitialized = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).Succeeded;
            IUIAutomation* uia = null;
            try
            {
                HRESULT hr = PInvoke.CoCreateInstance(
                    typeof(CUIAutomation8).GUID,
                    null,
                    CLSCTX.CLSCTX_INPROC_SERVER,
                    out uia);
                if (hr.Failed)
                {
                    Debug.WriteLine($"CUIAutomation8 initialization failed (0x{hr.Value:X8}).");
                    uia = null;
                }
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"CUIAutomation8 initialization failed: {failure.GetType().Name}.");
                uia = null;
            }

            try
            {
                nint uiaPtr = (nint)uia;
                foreach (Action<nint> work in queue.GetConsumingEnumerable())
                {
                    work(uiaPtr);
                }
            }
            finally
            {
                if (uia is not null) uia->Release();
                if (comInitialized) PInvoke.CoUninitialize();
            }
        }

        private TraySnapshot ReadSnapshot(IUIAutomation* uia)
        {
            var liveTooltips = new List<(string Tooltip, bool IsOverflow)>();
            bool foundAnyBridge = false;

            HWND shellBridge = FindBridge(ShellTrayClass);
            if (!shellBridge.IsNull)
            {
                foundAnyBridge = true;
                CollectNotifyItemTooltips(uia, shellBridge, isOverflow: false, liveTooltips);
            }

            HWND overflowBridge = FindBridge(OverflowXamlClass);
            if (!overflowBridge.IsNull)
            {
                foundAnyBridge = true;
                CollectNotifyItemTooltips(uia, overflowBridge, isOverflow: true, liveTooltips);
            }

            if (!foundAnyBridge)
                return TraySnapshot.Unavailable("Windows system tray host is unavailable.");

            IReadOnlyList<NotifyIconEntry> registryEntries = ReadNotifyIconRegistry();
            IReadOnlyList<TrayItemSnapshot> items = NotifyIconCorrelation.BuildSnapshots(liveTooltips, registryEntries, GetExecutableIconPng);
            return new TraySnapshot(true, items, null);
        }

        private byte[]? GetExecutableIconPng(string executablePath)
        {
            lock (_iconCacheGate)
            {
                if (_exeIconPngCache.TryGetValue(executablePath, out byte[]? cached))
                    return cached;
            }
            byte[]? png = null;
            try
            {
                ApplicationIcon? icon = ApplicationIconLoader.Load(executablePath);
                if (icon is not null)
                    png = NotifyIconCorrelation.EncodeBgraAsPng(icon.Width, icon.Height, icon.Pixels.AsSpan());
            }
            catch (Exception failure) when (IsExpectedFailure(failure) || failure is System.IO.IOException)
            {
                Debug.WriteLine($"Tray executable icon extraction failed: {failure.GetType().Name}.");
            }
            lock (_iconCacheGate)
            {
                if (_exeIconPngCache.Count >= 64) _exeIconPngCache.Clear();
                _exeIconPngCache[executablePath] = png;
            }
            return png;
        }

        private static bool InvokeLiveItem(IUIAutomation* uia, string itemId)
        {
            bool targetOverflow = itemId.StartsWith("overflow:", StringComparison.OrdinalIgnoreCase);
            HWND bridge = FindBridge(targetOverflow ? OverflowXamlClass : ShellTrayClass);
            if (bridge.IsNull) return false;

            IReadOnlyList<NotifyIconEntry> registryEntries = ReadNotifyIconRegistry();
            var liveElements = new List<(nint ElementPtr, string Tooltip)>();
            try
            {
                CollectNotifyItemElements(uia, bridge, liveElements);
                if (liveElements.Count == 0) return false;

                var tooltips = new List<(string Tooltip, bool IsOverflow)>(liveElements.Count);
                foreach (var (_, tooltip) in liveElements) tooltips.Add((tooltip, targetOverflow));

                IReadOnlyList<TrayItemSnapshot> snapshots = NotifyIconCorrelation.BuildSnapshots(tooltips, registryEntries);
                for (int i = 0; i < snapshots.Count && i < liveElements.Count; i++)
                {
                    if (string.Equals(snapshots[i].Id, itemId, StringComparison.OrdinalIgnoreCase))
                        return InvokeElement((IUIAutomationElement*)liveElements[i].ElementPtr);
                }
                return false;
            }
            finally
            {
                foreach (var (elementPtr, _) in liveElements)
                {
                    IUIAutomationElement* el = (IUIAutomationElement*)elementPtr;
                    if (el is not null) el->Release();
                }
            }
        }

        private static bool InvokeOverflowChevron(IUIAutomation* uia)
        {
            HWND bridge = FindBridge(ShellTrayClass);
            if (bridge.IsNull) return false;

            IUIAutomationElement* root = null;
            IUIAutomationTreeWalker* walker = null;
            IUIAutomationElement* chevron = null;
            try
            {
                root = uia->ElementFromHandle(bridge);
                if (root is null) return false;
                walker = uia->RawViewWalker;
                if (walker is null) return false;
                chevron = FindChevron(walker, root, 0);
                return chevron is not null && InvokeElement(chevron);
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Windows overflow chevron invoke failed: {failure.GetType().Name}.");
                return false;
            }
            finally
            {
                if (chevron is not null) chevron->Release();
                if (walker is not null) walker->Release();
                if (root is not null) root->Release();
            }
        }

        private static HWND FindBridge(string topLevelClass)
        {
            HWND top = PInvoke.FindWindow(topLevelClass, null);
            if (top.IsNull) return default;
            return PInvoke.FindWindowEx(top, default, XamlBridgeClass, null);
        }

        private static void CollectNotifyItemTooltips(
            IUIAutomation* uia,
            HWND bridge,
            bool isOverflow,
            List<(string Tooltip, bool IsOverflow)> destination)
        {
            IUIAutomationElement* root = null;
            IUIAutomationTreeWalker* walker = null;
            try
            {
                root = uia->ElementFromHandle(bridge);
                if (root is null) return;
                walker = uia->RawViewWalker;
                if (walker is null) return;
                WalkNotifyItems(walker, root, 0, elPtr =>
                {
                    IUIAutomationElement* el = (IUIAutomationElement*)elPtr;
                    try
                    {
                        string? name = ReadName(el);
                        if (!string.IsNullOrWhiteSpace(name))
                            destination.Add((name, isOverflow));
                    }
                    finally
                    {
                        el->Release();
                    }
                });
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray bridge enumeration failed: {failure.GetType().Name}.");
            }
            finally
            {
                if (walker is not null) walker->Release();
                if (root is not null) root->Release();
            }
        }

        private static void CollectNotifyItemElements(
            IUIAutomation* uia,
            HWND bridge,
            List<(nint ElementPtr, string Tooltip)> destination)
        {
            IUIAutomationElement* root = null;
            IUIAutomationTreeWalker* walker = null;
            try
            {
                root = uia->ElementFromHandle(bridge);
                if (root is null) return;
                walker = uia->RawViewWalker;
                if (walker is null) return;
                WalkNotifyItems(walker, root, 0, elPtr =>
                {
                    IUIAutomationElement* el = (IUIAutomationElement*)elPtr;
                    string? name = ReadName(el);
                    if (!string.IsNullOrWhiteSpace(name))
                        destination.Add((elPtr, name));
                    else
                        el->Release();
                });
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray live element lookup failed: {failure.GetType().Name}.");
            }
            finally
            {
                if (walker is not null) walker->Release();
                if (root is not null) root->Release();
            }
        }

        private static void WalkNotifyItems(
            IUIAutomationTreeWalker* walker,
            IUIAutomationElement* node,
            int depth,
            Action<nint> onNotifyItem)
        {
            if (depth > MaxWalkDepth) return;
            IUIAutomationElement* child = SafeGetFirstChild(walker, node);
            while (child is not null)
            {
                IUIAutomationElement* next = SafeGetNextSibling(walker, child);
                string? automationId = ReadAutomationId(child);
                if (string.Equals(automationId, NotifyItemAutomationId, StringComparison.Ordinal))
                {
                    // Ownership of 'child' transfers to callback.
                    onNotifyItem((nint)child);
                }
                else
                {
                    try
                    {
                        WalkNotifyItems(walker, child, depth + 1, onNotifyItem);
                    }
                    finally
                    {
                        child->Release();
                    }
                }
                child = next;
            }
        }

        private static IUIAutomationElement* FindChevron(IUIAutomationTreeWalker* walker, IUIAutomationElement* node, int depth)
        {
            if (depth > MaxWalkDepth) return null;
            IUIAutomationElement* child = SafeGetFirstChild(walker, node);
            while (child is not null)
            {
                IUIAutomationElement* next = SafeGetNextSibling(walker, child);
                string? automationId = ReadAutomationId(child);
                if (string.Equals(automationId, SystemTrayAutomationId, StringComparison.Ordinal))
                {
                    string? name = ReadName(child);
                    if (!string.IsNullOrWhiteSpace(name) &&
                        (name.Contains("Show Hidden Icons", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("hidden icon", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (next is not null) next->Release();
                        return child;
                    }
                }

                IUIAutomationElement* descendant = null;
                try
                {
                    descendant = FindChevron(walker, child, depth + 1);
                }
                finally
                {
                    child->Release();
                }
                if (descendant is not null)
                {
                    if (next is not null) next->Release();
                    return descendant;
                }
                child = next;
            }
            return null;
        }

        private static bool InvokeElement(IUIAutomationElement* element)
        {
            IUnknown* pattern = null;
            IUIAutomationInvokePattern* invoke = null;
            try
            {
                pattern = element->GetCurrentPattern(UIA_PATTERN_ID.UIA_InvokePatternId);
                if (pattern is null) return false;
                HRESULT qi = pattern->QueryInterface(out invoke);
                if (qi.Failed || invoke is null) return false;
                invoke->Invoke();
                return true;
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray UIA InvokePattern failed: {failure.GetType().Name}.");
                return false;
            }
            finally
            {
                if (invoke is not null) invoke->Release();
                if (pattern is not null) pattern->Release();
            }
        }

        private static IUIAutomationElement* SafeGetFirstChild(IUIAutomationTreeWalker* walker, IUIAutomationElement* node)
        {
            try { return walker->GetFirstChildElement(node); }
            catch (Exception failure) when (IsExpectedFailure(failure)) { return null; }
        }

        private static IUIAutomationElement* SafeGetNextSibling(IUIAutomationTreeWalker* walker, IUIAutomationElement* node)
        {
            try { return walker->GetNextSiblingElement(node); }
            catch (Exception failure) when (IsExpectedFailure(failure)) { return null; }
        }

        private static string? ReadAutomationId(IUIAutomationElement* element)
        {
            BSTR bstr = default;
            try
            {
                bstr = element->CurrentAutomationId;
                return bstr.Value is null ? null : Marshal.PtrToStringBSTR((nint)bstr.Value);
            }
            catch (Exception failure) when (IsExpectedFailure(failure)) { return null; }
            finally
            {
                if (bstr.Value is not null) Marshal.FreeBSTR((nint)bstr.Value);
            }
        }

        private static string? ReadName(IUIAutomationElement* element)
        {
            BSTR bstr = default;
            try
            {
                bstr = element->CurrentName;
                return bstr.Value is null ? null : Marshal.PtrToStringBSTR((nint)bstr.Value);
            }
            catch (Exception failure) when (IsExpectedFailure(failure)) { return null; }
            finally
            {
                if (bstr.Value is not null) Marshal.FreeBSTR((nint)bstr.Value);
            }
        }

        private static IReadOnlyList<NotifyIconEntry> ReadNotifyIconRegistry()
        {
            var entries = new List<NotifyIconEntry>();
            HashSet<string> runningProcessNames = ReadRunningProcessNames();
            try
            {
                using RegistryKey? root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsSubKey, writable: false);
                if (root is null) return entries;

                foreach (string subKeyName in root.GetSubKeyNames())
                {
                    try
                    {
                        using RegistryKey? sub = root.OpenSubKey(subKeyName, writable: false);
                        if (sub is null) continue;

                        string? exePath = sub.GetValue("ExecutablePath") as string;
                        string? exeName = NotifyIconCorrelation.ExtractExecutableName(exePath);
                        string? tooltip = sub.GetValue("InitialTooltip") as string;
                        string? iconGuid = sub.GetValue("IconGuid") as string;
                        bool? isPromoted = sub.GetValue("IsPromoted") is int promotedValue ? promotedValue != 0 : null;
                        byte[]? rawPng = sub.GetValue("IconSnapshot") as byte[];
                        byte[]? validPng = NotifyIconCorrelation.IsValidPng(rawPng) ? rawPng : null;
                        bool isRunning = !string.IsNullOrEmpty(exeName) && runningProcessNames.Contains(exeName);

                        entries.Add(new NotifyIconEntry(
                            subKeyName, exePath, exeName, tooltip, iconGuid, isPromoted, validPng, isRunning));
                    }
                    catch (Exception failure) when (IsExpectedFailure(failure))
                    {
                        // Skip unreadable subkeys without aborting enumeration.
                    }
                }
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"NotifyIconSettings read failed: {failure.GetType().Name}.");
            }
            return entries;
        }

        private static HashSet<string> ReadRunningProcessNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] processes = Process.GetProcesses();
            foreach (Process process in processes)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(process.ProcessName))
                        names.Add(process.ProcessName);
                }
                catch (Exception failure) when (IsExpectedFailure(failure)) { }
                finally { process.Dispose(); }
            }
            return names;
        }

        private static bool IsExpectedFailure(Exception failure) => failure is COMException
            or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
            or Win32Exception or ArgumentException or System.Security.SecurityException;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            BlockingCollection<Action<nint>>? queue;
            Thread? worker;
            lock (_workerGate)
            {
                queue = _queue;
                worker = _worker;
                if (queue is not null) queue.CompleteAdding();
            }
            if (queue is null) return;
            if (worker is not null && Thread.CurrentThread != worker && worker.IsAlive)
                worker.Join(TimeSpan.FromMilliseconds(1500));
            queue.Dispose();
            lock (_workerGate)
            {
                if (ReferenceEquals(_queue, queue)) _queue = null;
                if (ReferenceEquals(_worker, worker)) _worker = null;
            }
            lock (_iconCacheGate) _exeIconPngCache.Clear();
        }
    }
}
