using System.Runtime.InteropServices;
using Microsoft.Win32;
using static ColorProfileKeeper.Native;

namespace ColorProfileKeeper;

internal enum ChangeSource { Display, Device, Resume, Registry }

/// <summary>
/// Event-driven, zero-polling watcher. Everything is delivered on the UI thread:
///  - WM_DISPLAYCHANGE: desktop layout, resolution, monitor added/removed from the desktop, HDR toggles.
///  - WM_DEVICECHANGE (monitor interface): cable plugged/unplugged, including monitors not on the desktop.
///  - WM_POWERBROADCAST resume: monitors often renegotiate after sleep.
///  - RegNotifyChangeKeyValue on the per-user ICM key: another app or Settings changed a profile.
/// The hidden window is a top-level window (not HWND_MESSAGE), because message-only windows
/// do not receive broadcast messages like WM_DISPLAYCHANGE.
/// </summary>
internal sealed class ChangeWatcher : NativeWindow, IDisposable
{
    private const string IcmKeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\ICM";

    private readonly SynchronizationContext _ui;
    private IntPtr _devNotify;
    private RegistryKey? _icmKey;
    private AutoResetEvent? _regEvent;
    private RegisteredWaitHandle? _regWait;
    private bool _disposed;

    public event Action<ChangeSource>? Changed;

    public ChangeWatcher()
    {
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Create on the UI thread.");

        CreateHandle(new CreateParams { Caption = "ColorProfileKeeper.Watcher" });

        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_MONITOR,
        };
        _devNotify = RegisterDeviceNotification(Handle, ref filter, DEVICE_NOTIFY_WINDOW_HANDLE);
        if (_devNotify == IntPtr.Zero)
            Log.Write($"RegisterDeviceNotification failed ({Marshal.GetLastWin32Error()}); relying on WM_DISPLAYCHANGE only.");

        StartRegistryWatch();
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_DISPLAYCHANGE:
                Changed?.Invoke(ChangeSource.Display);
                break;
            case WM_DEVICECHANGE when (int)m.WParam is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE:
                Changed?.Invoke(ChangeSource.Device);
                break;
            case WM_POWERBROADCAST when (int)m.WParam == PBT_APMRESUMEAUTOMATIC:
                Changed?.Invoke(ChangeSource.Resume);
                break;
        }
        base.WndProc(ref m);
    }

    private void StartRegistryWatch()
    {
        // Create it if missing (a new Windows user has none until a profile is first set), so watching starts now
        // instead of after the next restart. It is the key Windows itself writes per-user profiles to.
        try { _icmKey = Registry.CurrentUser.CreateSubKey(IcmKeyPath, writable: false); }
        catch (Exception ex) { Log.Write($"Could not open HKCU\\{IcmKeyPath} ({ex.Message}); profile-change watching disabled."); }
        if (_icmKey is null) return;

        _regEvent = new AutoResetEvent(false);
        if (!ArmRegistry()) return;

        // Shares the thread pool's wait thread; no thread of our own.
        _regWait = ThreadPool.RegisterWaitForSingleObject(_regEvent, (_, _) =>
            _ui.Post(_ =>
            {
                // A change can be queued here just before Dispose; by the time it runs the key is gone.
                if (_disposed) return;
                ArmRegistry(); // one-shot: re-arm before handling so nothing is missed
                Changed?.Invoke(ChangeSource.Registry);
            }, null),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private bool ArmRegistry()
    {
        if (_icmKey is null || _regEvent is null) return false;
        int rc = RegNotifyChangeKeyValue(_icmKey.Handle, watchSubtree: true,
            REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
            _regEvent.SafeWaitHandle, asynchronous: true);
        if (rc != 0) Log.Write($"RegNotifyChangeKeyValue failed ({rc}).");
        return rc == 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Wait for a callback that is already running, so none posts after the key and event are disposed.
        if (_regWait is not null)
        {
            using var done = new ManualResetEvent(false);
            if (_regWait.Unregister(done)) done.WaitOne(TimeSpan.FromSeconds(2));
        }
        _icmKey?.Dispose();
        _regEvent?.Dispose();
        if (_devNotify != IntPtr.Zero) { UnregisterDeviceNotification(_devNotify); _devNotify = IntPtr.Zero; }
        DestroyHandle();
    }
}
