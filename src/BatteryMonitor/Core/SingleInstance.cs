using System.Security.AccessControl;
using System.Security.Principal;

namespace BatteryMonitor.Core;

/// <summary>
/// One running copy per user session, plus "show window" and "exit" signals that a
/// second launch (or the installer, via --exit) sends to the running copy.
///
/// The named kernel objects are created with an access list that allows only the
/// current user, so other accounts in the session can't open or signal them. Signal
/// events that already exist when we start (while we hold the instance lock) were made
/// by someone else, so they are not trusted. Programs running as the same user can still
/// signal; they could equally just end the process, so that is not a boundary.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string LockName = @"Local\BatteryMonitor.v2";
    public const string ShowEventName = LockName + ".Show";
    public const string ExitEventName = LockName + ".Exit";

    private readonly Mutex? _lock;
    private EventWaitHandle? _showEvent, _exitEvent;
    private RegisteredWaitHandle? _showWait, _exitWait;

    /// <summary>True when this process owns the lock and should run.</summary>
    public bool IsFirst { get; }

    /// <summary>True when the lock exists but its access list shuts us out (another account made it).</summary>
    public bool IsBlocked { get; }

    public SingleInstance(string lockName = LockName)
    {
        try
        {
            _lock = MutexAcl.Create(true, lockName, out bool created, CurrentUserMutexSecurity());
            IsFirst = created;
        }
        catch (UnauthorizedAccessException)
        {
            IsBlocked = true;
            Log.Info("Instance lock exists but is not accessible to this user; not starting");
        }
    }

    /// <summary>Asks the running copy to show its window or exit. Returns false if none was listening.</summary>
    public static bool Signal(bool exit, string? eventName = null)
    {
        eventName ??= exit ? ExitEventName : ShowEventName;
        if (!EventWaitHandleAcl.TryOpenExisting(eventName, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, out var handle))
            return false;
        using (handle) return handle.Set();
    }

    /// <summary>Starts listening for signals. Call only when <see cref="IsFirst"/>.</summary>
    public void Listen(Action onShow, Action onExit, string showName = ShowEventName, string exitName = ExitEventName)
    {
        _showEvent = CreateOwnedEvent(showName);
        _exitEvent = CreateOwnedEvent(exitName);
        if (_showEvent is not null)
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
        if (_exitEvent is not null)
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => onExit(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    private static EventWaitHandle? CreateOwnedEvent(string name)
    {
        try
        {
            var handle = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out bool created, CurrentUserEventSecurity());
            if (created) return handle;
            // We hold the instance lock, so nobody legitimate could have made this first.
            handle.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
        }
        Log.Info($"Signal {name} was pre-created by another process; ignoring it");
        return null;
    }

    private static SecurityIdentifier CurrentUser => WindowsIdentity.GetCurrent().User!;

    private static MutexSecurity CurrentUserMutexSecurity()
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(CurrentUser, MutexRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private static EventWaitHandleSecurity CurrentUserEventSecurity()
    {
        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new EventWaitHandleAccessRule(CurrentUser, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        return security;
    }

    public void Dispose()
    {
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _showEvent?.Dispose();
        _exitEvent?.Dispose();
        if (_lock is not null)
        {
            if (IsFirst) _lock.ReleaseMutex();
            _lock.Dispose();
        }
    }
}
