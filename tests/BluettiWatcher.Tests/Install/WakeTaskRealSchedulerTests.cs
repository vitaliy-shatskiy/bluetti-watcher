using System.Globalization;
using System.Security.Principal;
using BluettiWatcher.Install.Windows;
using BluettiWatcher.Io;

namespace BluettiWatcher.Tests.Install;

/// <summary>The seam: the XML and the access list as the real Task Scheduler gives them back, after an arm too, and its own refusal.</summary>
[Trait("Category", "Integration")]
public sealed class WakeTaskRealSchedulerTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2099-07-08T01:30:00+03:00", CultureInfo.InvariantCulture);   // never reached: it wakes no PC

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string UserSid
    {
        get
        {
            using var me = WindowsIdentity.GetCurrent();
            return me.User!.Value;   // a process token always names its user
        }
    }

    private static ScheduledWakeTask Wake(TestTask test) => new(new StationConfig { WakeTaskName = test.Name }, test.Tasks, _ => { });

    [Fact]
    public async Task The_wake_task_is_registered_armed_read_back_disarmed_and_removed()
    {
        using var test = new TestTask();
        Assert.Null(WakeTask.Register(test.Tasks, test.Name, UserSid));
        Assert.Equal(ScheduledTaskState.Disabled, test.Tasks.Read(test.Name)?.State);

        var armed = await Wake(test).ArmAsync(At, Ct);
        Assert.True(armed.Ok, armed.Detail);
        var task = test.Tasks.Read(test.Name)!;   // just armed
        Assert.Equal((At, true, ScheduledTaskState.Ready), (WakeTask.TimeOf(task.Xml), task.Enabled, task.State));
        Assert.Null(TaskAccess.Problem(task.Sddl, UserSid));

        Assert.Equal(new WakeTaskResult(true, "disarmed Disabled"), await Wake(test).DisarmAsync(Ct));
    }

    // an update, then an uninstall, in the middle of a cut: what the scheduler writes back after an arm is still ours
    [Fact]
    public async Task An_armed_wake_task_is_replaced_by_an_install_and_removed_by_an_uninstall()
    {
        using var test = new TestTask();
        Assert.Null(WakeTask.Register(test.Tasks, test.Name, UserSid));
        Assert.True((await Wake(test).ArmAsync(At, Ct)).Ok);
        Assert.Null(WakeTask.Register(test.Tasks, test.Name, UserSid));
        Assert.False(test.Tasks.Read(test.Name)?.Enabled);

        Assert.True((await Wake(test).ArmAsync(At, Ct)).Ok);
        Assert.Null(WakeTask.Remove(test.Tasks, test.Name, UserSid));
        Assert.Null(test.Tasks.Read(test.Name));
    }

    [Fact]
    public async Task A_task_the_user_may_not_change_is_named_with_what_to_do()
    {
        using var me = WindowsIdentity.GetCurrent();
        Assert.SkipWhen(new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator), "an administrator may change every task");
        using var test = new TestTask();
        // the user may read and delete it and set its access list, so that the test can clean up
        Assert.Null(WakeTask.Register(test.Tasks, test.Name, UserSid));
        test.Tasks.SetSecurity(test.Name, $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRSDWD;;;{UserSid})");
        string what = $"Delete '{test.Name}' in Windows' Task Scheduler, opened as administrator";
        var refused = await Wake(test).ArmAsync(At, Ct);
        Assert.False(refused.Ok);
        Assert.Contains(what, refused.Detail, StringComparison.Ordinal);
        // the scheduler lets only who may change the task change its access list too: the grant needs elevation
        Assert.Contains(what, TaskAccess.Grant(test.Tasks, test.Name, UserSid), StringComparison.Ordinal);
    }
}
