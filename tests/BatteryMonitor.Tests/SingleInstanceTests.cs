using System.Security.AccessControl;
using System.Security.Principal;
using BatteryMonitor.Core;

namespace BatteryMonitor.Tests;

public class SingleInstanceTests
{
    // Unique names so tests never collide with a running copy of the app or each other.
    private readonly string _lock = $@"Local\BatteryMonitor.test.{Guid.NewGuid():N}";
    private string Show => _lock + ".Show";
    private string Exit => _lock + ".Exit";

    [Fact]
    public void Second_instance_is_not_first_and_can_signal_the_first()
    {
        using var first = new SingleInstance(_lock);
        using var shown = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        first.Listen(shown.Set, exited.Set, Show, Exit);

        bool secondIsFirst = RunOnOtherThread(() =>
        {
            using var second = new SingleInstance(_lock);
            return second.IsFirst;
        });

        Assert.True(first.IsFirst);
        Assert.False(secondIsFirst);
        Assert.True(SingleInstance.Signal(exit: false, Show));
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(SingleInstance.Signal(exit: true, Exit));
        Assert.True(exited.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Lock_and_events_allow_only_the_current_user()
    {
        using var instance = new SingleInstance(_lock);
        instance.Listen(() => { }, () => { }, Show, Exit);
        var me = WindowsIdentity.GetCurrent().User!;

        using var handle = EventWaitHandle.OpenExisting(Exit);
        var rules = handle.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));

        var rule = Assert.Single(rules.Cast<EventWaitHandleAccessRule>());
        Assert.Equal(me, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
    }

    [Fact]
    public void Pre_existing_signal_event_is_not_trusted()
    {
        // Someone creates the exit event before the app starts...
        using var squatter = new EventWaitHandle(false, EventResetMode.AutoReset, Exit);
        using var instance = new SingleInstance(_lock);
        using var exited = new ManualResetEventSlim();
        instance.Listen(() => { }, exited.Set, Show, Exit);

        // ...and fires it: the app must not be listening on it.
        squatter.Set();
        Assert.False(exited.Wait(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public void Signal_returns_false_when_nothing_is_running()
    {
        Assert.False(SingleInstance.Signal(exit: true, Exit));
    }

    /// <summary>Mutex ownership is per thread, so a "second instance" must use another thread.</summary>
    private static T RunOnOtherThread<T>(Func<T> func)
    {
        T result = default!;
        var thread = new Thread(() => result = func());
        thread.Start();
        thread.Join();
        return result;
    }
}
