using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>
/// The seam: the order of the COM methods, the strings and the variants, and what the scheduler keeps of a task, show only
/// against the real Task Scheduler.
/// </summary>
[Trait("Category", "Integration")]
public sealed class WindowsScheduledTasksTests
{
    private const int NotFound = 2;

    private static string StartBoundary(ScheduledTaskInfo task) => task.Xml.Split("<StartBoundary>")[1].Split("</StartBoundary>")[0];

    [Fact]
    public void A_task_is_registered_read_back_changed_and_deleted()
    {
        using var test = new TestTask();
        var tasks = test.Tasks;
        Assert.Null(tasks.Read(test.Name));

        tasks.Register(test.Name, TestTask.Xml(), TestTask.Sddl);
        var registered = tasks.Read(test.Name)!;
        Assert.Equal("2026-01-01T00:00:00", StartBoundary(registered));
        Assert.StartsWith("D:", registered.Sddl, StringComparison.Ordinal);
        Assert.Contains(";;;BA)", registered.Sddl, StringComparison.Ordinal);
        Assert.Equal((ScheduledTaskState.Disabled, false), (registered.State, registered.Enabled));

        var at = new DateTimeOffset(2099, 5, 6, 7, 8, 9, TimeSpan.FromHours(3));
        tasks.SetTriggerTime(test.Name, at);
        var timed = tasks.Read(test.Name)!;
        Assert.Equal(at, DateTimeOffset.Parse(StartBoundary(timed), CultureInfo.InvariantCulture));   // the same instant: the scheduler writes its own offset
        // arming the wake must neither enable the task by itself nor take away the user's right to disarm it
        Assert.Equal((registered.Sddl, false), (timed.Sddl, timed.Enabled));

        tasks.SetEnabled(test.Name, true);
        var enabled = tasks.Read(test.Name)!;
        Assert.Equal((ScheduledTaskState.Ready, true), (enabled.State, enabled.Enabled));
        tasks.SetEnabled(test.Name, false);
        Assert.Equal(ScheduledTaskState.Disabled, tasks.Read(test.Name)!.State);

        tasks.SetSecurity(test.Name, TestTask.Sddl + "(A;;FR;;;BU)");
        Assert.Contains(";;;BU)", tasks.Read(test.Name)!.Sddl, StringComparison.Ordinal);

        Assert.True(tasks.Delete(test.Name));
        Assert.Null(tasks.Read(test.Name));
        Assert.False(tasks.Delete(test.Name));
    }

    [Fact]
    public async Task A_task_is_started_and_stopped()
    {
        using var me = Process.GetCurrentProcess();
        Assert.SkipWhen(me.SessionId == 0, "an interactive task starts only in a signed-in user's session");
        using var test = new TestTask();
        test.Tasks.Register(test.Name, TestTask.Xml(seconds: 20), TestTask.Sddl);
        test.Tasks.SetEnabled(test.Name, true);

        test.Tasks.Start(test.Name);
        Assert.Equal(ScheduledTaskState.Running, await StateAsync(test, ScheduledTaskState.Running));
        test.Tasks.Stop(test.Name);
        Assert.Equal(ScheduledTaskState.Ready, await StateAsync(test, ScheduledTaskState.Ready));
    }

    /// <summary>The state once it is <paramref name="wanted"/>, or the last one after 10 seconds: the scheduler starts and ends a task on its own time.</summary>
    private static async Task<ScheduledTaskState> StateAsync(TestTask test, ScheduledTaskState wanted)
    {
        for (int left = 200; ; left--)
        {
            var state = test.Tasks.Read(test.Name)!.State;
            if (state == wanted || left == 0) return state;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void A_time_is_set_only_on_a_task_with_one_time_trigger()
    {
        using var test = new TestTask();
        test.Tasks.Register(test.Name, TestTask.Xml(triggers: 2), TestTask.Sddl);
        Assert.Throws<InvalidOperationException>(() => test.Tasks.SetTriggerTime(test.Name, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void A_refused_call_carries_the_windows_error()
    {
        using var test = new TestTask();
        Assert.Equal(NotFound, Assert.Throws<Win32Exception>(() => test.Tasks.SetEnabled(test.Name, true)).NativeErrorCode);
        var refused = Assert.Throws<Win32Exception>(() => test.Tasks.Register(test.Name, "<Task/>", TestTask.Sddl));
        Assert.StartsWith($"could not register the task '{test.Name}': ", refused.Message, StringComparison.Ordinal);
    }
}
